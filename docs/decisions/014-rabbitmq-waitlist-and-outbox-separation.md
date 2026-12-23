# ADR-014: RabbitMQ slot waitlist and a separate workflow outbox

## Status

Accepted (2026-12-23, Phase 11)

## Context

A cancelled booking frees a slot that another patient may want. The clinic needs a waitlist that offers the
slot to the oldest matching patient, gives them a limited time to accept, and moves on when they do not
answer. That work must survive a stopped broker, a crashed process, duplicate messages, and an accept that
arrives at the same moment as the expiry.

The email pipeline already has an outbox (`EmailOutboxMessages`), polled every five seconds, with its own
queue and broker policy. The phase plan reserved ADR number `012` for this record, but Phase 9 took it.

## Decision

1. **Workflow messages get their own outbox.** `OutboxMessages` holds RabbitMQ commands now and is shaped
   for Kafka events in Phase 12 (`Transport`, `Destination`, `MessageKey`, `SchemaVersion`, `TraceParent`).
   The dispatcher, queue, and consumer for `email-delivery` are unchanged. Offer and cancellation emails are
   ordinary `EmailOutboxMessages` rows.

2. **Every step commits its next message with its own state.** A cancel commits the booking change, the
   cancellation email, and `waitlist.slot-opened` together. An offer commits the entry, the offer email, and
   `waitlist.offer-made` together. The plan published the expiry message after the commit, which would
   leave an offer that never expires if the process died in between.

3. **The broker is the timer.** `waitlist-offer-expiry` is a quorum queue with one queue-level
   `x-message-ttl` equal to `Waitlist:OfferTtl`. It dead-letters to `waitlist-matching` with the key
   `waitlist.offer-expired`. RabbitMQ expires messages only at the head of a queue, so one TTL for the
   whole queue keeps expiry order equal to arrival order. A per-message TTL would not.

4. **Limits live in queue arguments, not a broker policy.** `waitlist-matching` declares a delivery limit of
   10 and dead-letters to `waitlist-matching.failed`. All dead-lettering uses `at-least-once` with
   `reject-publish`. A new broker needs no manual step. The cost is that a queue's arguments cannot change in
   place, so a new `OfferTtl` needs the delay queue deleted first ([deployment.md](../deployment.md)).

5. **An offer does not hold the slot.** Anyone can still book it through the normal route, and the GiST
   exclusion from [ADR 013](013-partial-gist-slots-and-signalr11-messagepack.md) decides who wins. If the slot
   is gone at accept time the patient gets `409 bookings.slot-unavailable`, and the entry returns to `Waiting`
   with its original `CreatedAtUtc`, so they keep their place.

6. **Consumers claim first and lock per clinic day.** The first statement in each handler transaction inserts
   `(MessageId, ConsumerName)` into `InboxMessageConsumers`, so a duplicate stops at the primary key. Matching
   then takes `pg_advisory_xact_lock` on the clinic and UTC date, and rejects a slot that overlaps an active
   booking or a live offer. The oldest entry is claimed with `FOR UPDATE SKIP LOCKED`.

7. **Accept and expiry meet at `xmin`.** `WaitlistEntry` carries a shadow `xmin` token, so exactly one of
   `Claimed` and `Expired` commits. The expiry message carries the entry id and the offer's expiry time. A
   message that does not match the current offer is acknowledged as stale, and one that arrives early is staged
   again with a delay.

8. **Accept reuses `BookingPlacement`.** The entry becomes `Claimed` in the booking's own transaction. The
   idempotency key is derived from the entry and the offer, so a double click returns the same booking.

9. **Dispatch is woken after commit, with a heartbeat behind it.** An in-process signal fires once the
   transaction commits. One five-second heartbeat covers rows from a crashed process or another instance.
   Workers claim batches of 20 with `FOR UPDATE SKIP LOCKED` and mark a row dispatched only after the broker
   confirms it. Worker counts are capped at a quarter of the connection pool.

10. **Matching rules.** An entry matches when its duration fits in the freed window and its preferred date is
    the slot's UTC date. The offer starts at the freed start. No offer is made when the slot starts within
    `OfferTtl`. Deleted or locked-out patients and deleted clinics are skipped.

## Measurements

No latency benchmark was run for this phase. The plan's dispatch target of under 50 ms is not verified.
Phase 13 measures outbox catch-up under load. Behavior is covered by tests that run real PostgreSQL,
RabbitMQ, and SMTP containers (`WaitlistWorkflowTests`, `WorkflowOutboxDispatcherTests`).

## Consequences

### Positive

- A broker outage delays offers and never loses them.
- An ignored offer reaches the next patient without a scheduler or a polling query over entries.
- The email pipeline kept its code, queue, and policy.

### Negative

- Two outboxes and two dispatchers exist side by side.
- Delivery is at least once. The inbox makes the database effects happen once, but an offer email can still be
  sent twice, as described in [the email knowledge file](../knowledge/rabbitmq-email-delivery.md).
- Dispatched outbox rows are purged after 7 days. Inbox rows are not purged and grow by one small row per message.
- Some freed time is never offered, although it stays bookable:
  - a freed window that is partly rebooked, or that overlaps a live offer
  - the leftover of a longer window, because a re-offer after an expiry or a leave uses the offered window
  - a slot whose offered patient is hard-deleted
  - a slot whose blocking booking is cancelled in the short gap between accept's overlap check and the
    entry's return to `Waiting` (`inferred`)

### Mitigations

- `waitlist-matching.failed` holds malformed or exhausted messages for inspection.
- The waitlist routes read the database, so a client that misses the realtime event or the email still
  sees its offer in `GET /api/waitlist/mine`.

### Alternatives considered

- **Generalize `EmailOutboxMessages`.** It would touch a working pipeline and its stored rows for no gain in behavior.
- **A scheduled job that scans for expired offers.** Simpler, but it adds steady polling and a delay of up to one interval.
- **RabbitMQ's delayed-message plugin or per-message TTL.** The first adds a plugin to run, the second blocks
  behind the head of the queue.
- **Hold the slot during the offer.** It would block a patient ready to book now for up to `OfferTtl`.
