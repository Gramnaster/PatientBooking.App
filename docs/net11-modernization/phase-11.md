# Phase 11 - RabbitMQ 4.3.4 Slot Waitlist, Expiring Offers & Low-Latency Outbox

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## 1. Context & Settled Decisions
- **Why expand RabbitMQ here:** A **Clinic Slot Waitlist with expiring 15-minute offers** showcases every RabbitMQ strength Kafka cannot cleanly replace: point-to-point work commands, competing consumers, per-message ack/reject/DLQ, and broker-driven TTL/dead-letter expiry cascades.
- **Queue-level `x-message-ttl` (NOT per-message `Expiration`) (`measured` on `rabbitmq:4.3.4-management-alpine`):**
  - Per-message TTL suffers from head-of-line blocking because RabbitMQ only evaluates expiration at the head of the queue.
  - Uniform **queue-level `x-message-ttl`** on quorum queue `waitlist-offer-expiry` (`x-dead-letter-exchange: patientbooking.workflows`, `x-dead-letter-routing-key: waitlist.offer-expired`, `x-dead-letter-strategy: at-least-once`, `x-overflow: reject-publish`) guarantees FIFO order equals expiry order with zero plugins. Verified live (`x-first-death-reason=expired`).
- **Keep `EmailOutboxMessage` untouched:** Preserve `EmailOutboxMessage` -> `EmailOutboxDispatcher` -> `email-delivery` -> `EmailDeliveryConsumer` verbatim. Add **`OutboxMessage`** for RabbitMQ workflow commands (Phase 11) and Kafka domain events (Phase 12) with W3C `TraceParent` propagation (solving Lesson 56's trace break for workflow and event pipelines without altering the email pipeline).
- **Low-latency, low-allocation dispatch & claim-first inbox:**
  - Pair PostgreSQL **`FOR UPDATE SKIP LOCKED`** batch claiming with an **after-commit** `IOutboxWakeUp` (`Channel<bool>` capacity 1, `DropWrite`) pulsed strictly *after* `CommitAsync()` returns (< 50 ms dispatch; pulsing before commit wakes workers before row visibility).
  - Bound competing outbox workers with a **pool-aware cap** (`min(configured, max(1, floor(poolMax / (2 * workerGroups))))`), wake one additional idle worker only when a full batch is claimed, and restrict fallback timer polling + batched retention purging (`LIMIT 1000` CTE delete) to worker `0` so idle workers add zero DB load.
  - Mark claimed batches complete in **1 PostgreSQL round trip** via `WHERE "Id" = ANY(@processedIds)` / `unnest(...)`, and reuse pooled publisher-confirm AMQP channels (`ConcurrentBag<IChannel>`) so concurrent dispatchers never serialize on one channel (1 RPC per publish vs 5 in legacy [RabbitMqEmailPublisher.cs](../../PatientBooking.Api.Infrastructure/Messaging/RabbitMqEmailPublisher.cs)).
  - Use a **claim-first PK-locked inbox** (`InboxMessageConsumer` with `INSERT ... ON CONFLICT DO NOTHING` as the first statement inside the consumer transaction) so the primary key serializes duplicate deliveries with zero read-then-write race and no extra advisory lock.

## 2. Target Metrics
- **New Domain Entities:**
  - `WaitlistEntry` (`ClinicId`, `PatientId`, `PreferredDateUtc`, `DurationMinutes`, `Status`: `Waiting -> Offered -> Claimed | Expired | Cancelled`, `OfferedSlotStartUtc`, `OfferedSlotEndUtc`, `OfferExpiresAtUtc`, `CreatedAtUtc`) with shadow `xmin` optimistic concurrency and partial unique active index `("ClinicId", "PatientId", "PreferredDateUtc") WHERE ("Status" IN ('Waiting', 'Offered'))`.
  - `OutboxMessage` (`Id` UUIDv7, `Transport`: `RabbitMq` | `Kafka`, `Destination`, `MessageKey`, `EventType`, `SchemaVersion`, `Payload`, `TraceParent`, `CreatedAtUtc`, `DispatchedAtUtc`, `DispatchAttempts`, `NextAttemptAtUtc`, `LastError`) with partial indexes `("CreatedAtUtc") WHERE ("DispatchedAtUtc" IS NULL)` and `("DispatchedAtUtc") WHERE ("DispatchedAtUtc" IS NOT NULL)` (for batched retention purges).
  - `InboxMessageConsumer` (composite PK `("MessageId", "ConsumerName")`, `ProcessedAtUtc`) for claim-first exactly-once workflow consumption.
- **REST Surface:** 50 existing routes stay byte-identical + **5** new explicitly authorized routes -> **55** total (0 unmarked):
  - `POST /api/clinic/{clinicId}/waitlist` (Patient joins waitlist)
  - `GET /api/waitlist/mine` (Patient lists active entries & offers)
  - `DELETE /api/waitlist/{entryId}` (Patient leaves waitlist)
  - `POST /api/waitlist/{entryId}/accept` (Patient accepts active unexpired offer -> atomically books the slot + marks `Claimed`)
  - `GET /api/clinic/{clinicId}/waitlist` (`AdminOrEmployee` views clinic waitlist)
- **RabbitMQ `4.3.4` Topology (alongside untouched `email-delivery`):**
  - Exchange `patientbooking.workflows` (`direct`, durable).
  - Quorum queue `waitlist-matching` bound to `waitlist.slot-opened` and `waitlist.offer-expired`, with policy-backed retry limit + DLQ `waitlist-matching.failed`.
  - Quorum delay queue `waitlist-offer-expiry` with uniform queue-level `x-message-ttl` (`WaitlistOptions.OfferTtl`, default `15 min`, configurable to `1.5 s` in tests), `x-dead-letter-exchange: patientbooking.workflows`, `x-dead-letter-routing-key: waitlist.offer-expired`, `x-dead-letter-strategy: at-least-once`, `x-overflow: reject-publish`.

## 3. Planned Changes

1. **Domain Entities & Fuzzing (`Domain` & `Common`):**
   - Add `WaitlistStatus` and `OutboxTransport` enums, `WaitlistEntry` (encapsulated `Create`, `OfferSlot`, `Accept`, `Expire`, `Cancel` returning `Outcome`), `WaitlistErrors`, and `OutboxMessage`.
   - Zero-Docker `WaitlistEntryTests` + `CsCheck` state-machine fuzzing over arbitrary offer windows and clocks.

2. **Persistence & Additive Migration (`Infrastructure`):**
   - Add `DbSet<WaitlistEntry>`, `DbSet<OutboxMessage>`, and `DbSet<InboxMessageConsumer>` to `PatientBookingDbContext` and `IPatientBookingDbContext`.
   - Configure shadow `xmin` on `WaitlistEntry`, partial active unique index, partial undispatched + processed indexes on `OutboxMessage`, and composite PK on `InboxMessageConsumer`.
   - Generate additive migration `AddWaitlistAndWorkflowOutbox`.

3. **Application Slices & Cancellation Hook (`Application`):**
   - Add vertical slices under `Features/Waitlist/` registered explicitly in `ApplicationModule.AddApplication()` and register their DTOs in Phase 9's `ApiJsonSerializerContext`.
   - Update `CancelBookingHandler` and `CancelClinicBookingHandler` to wrap booking cancellation + cancellation `EmailOutboxMessage` + `OutboxMessage` (`Transport = RabbitMq`, `Destination = "waitlist.slot-opened"`, `TraceParent = Activity.Current?.Id`) in one PostgreSQL transaction, then signal `IOutboxWakeUp.NotifyRabbitMq()` strictly after commit.
   - `AcceptWaitlistOfferHandler`: atomically validates the unexpired `Offered` entry, books the slot (reusing `BookingPlacement`), and transitions `WaitlistEntry` to `Claimed`.

4. **RabbitMQ Workflow Publisher, Low-Latency Dispatcher & Competing Consumer (`Infrastructure` + `Api`):**
   - Add `RabbitMqWorkflowPublisher` (`IWorkflowCommandPublisher`): pooled publisher-confirm channels (`ConcurrentBag<IChannel>` renting open channels and bounding count to peak concurrent publishers), `mandatory: true`, W3C `traceparent` AMQP header propagation, topology declared once per connection lifecycle (cutting 5 AMQP RPCs per message down to 1 vs [RabbitMqEmailPublisher.cs](../../PatientBooking.Api.Infrastructure/Messaging/RabbitMqEmailPublisher.cs)), and `[JsonSerializable]` UTF-8 serialization via Phase 9's `RecyclableMemoryStreamManager`.
   - Add `WorkflowOutboxDispatcher` (`BackgroundService` with pool-aware worker cap, strict after-commit `IOutboxWakeUp` pulse, cascading full-batch wakeups, worker-0-only 5 s fallback + batched `LIMIT 1000` retention purge, `FOR UPDATE SKIP LOCKED` claiming, and single-round-trip `ANY(@processedIds)` batch completion after broker confirms).
   - Add `WaitlistMatchingWorker` (`BackgroundService`, manual ack, `CreateChannelOptions(..., consumerDispatchConcurrency: concurrency)`, `BasicQosAsync(0, concurrency, global: false)`, `BasicRejectAsync(requeue: true)` on transient error, `BasicNack(requeue: false)` on malformed payload):
     - Runs claim-first `INSERT INTO "InboxMessageConsumers" ... ON CONFLICT DO NOTHING` inside the handler transaction (zero duplicate execution on redelivery) and takes `pg_advisory_xact_lock(hashtextextended(@slotKey, 0))` to guarantee out-of-order safety across parallel workers.
     - `SlotOpened`: verify slot is still free, claim oldest `Waiting` entry via `FOR UPDATE SKIP LOCKED`, transition to `Offered`, stage offer email in `EmailOutboxMessages`, commit, publish expiry message to `waitlist-offer-expiry`, and push SignalR MessagePack `WaitlistOfferReceived` to `Clients.User(patientUserId)`.
     - `OfferExpired`: if entry is still `Offered` and `OfferExpiresAtUtc <= now`, mark `Expired`, commit, and trigger matching for the next `Waiting` patient. Ack idempotently if already `Claimed` or `Cancelled`.
   - Emit `ActivitySource("PatientBooking.Workflows")` spans linked via W3C `traceparent` (register in `ServiceDefaultsExtensions.cs`).

5. **Tests & Docs:**
   - Full RabbitMQ + PostgreSQL + SignalR integration tests:
     1. Booking cancellation atomically stages cancellation email + `SlotOpened` while RabbitMQ is stopped, then delivers both on recovery.
     2. FIFO waitlist offer + accept before TTL books the slot and leaves Patient B `Waiting`.
     3. Real RabbitMQ TTL/DLX cascade (`OfferTtl = 1500ms`): Patient A ignores offer -> `waitlist-offer-expiry` dead-letters after 1.5 s -> Patient A marked `Expired` -> Patient B automatically receives offer (email + SignalR).
     4. **Deterministic PG-trigger race test (zero `Task.Delay` flakiness):** attach a temporary `BEFORE INSERT` trigger on `OutboxMessages` (`NEW."NextAttemptAtUtc" := now() + interval '1 day'`) to hold `SlotOpened`/`OfferExpired` deterministically while racing accept-vs-expiry and cancel-vs-offer HTTP calls, then drop the trigger and release rows; assert `xmin` + PK-locked inbox guarantee exactly one outcome (`Claimed` or `Expired`) and zero double-offers.
     5. Malformed message on `waitlist-matching` dead-letters immediately to `waitlist-matching.failed`.
   - Write ADR `014` (`014-rabbitmq-waitlist-and-outbox-separation.md`); update RabbitMQ docs, `docs/deployment.md`, and `AGENTS.md`.

## 4. Verification Gate (Phase 11)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
4. `dotnet test PatientBooking.App.slnx` -> all prior tests + untouched `email-delivery` regression tests + `ArchUnitNET` + `CsCheck` + Waitlist RabbitMQ TTL/DLX cascade + PG-trigger race tests pass.
5. Navigator: `get_endpoint_map` -> **55** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
6. Aspire local smoke (`aspire start --non-interactive --isolated`): cancel booking -> single correlated trace spans HTTP -> Postgres -> `WorkflowOutboxDispatcher` -> RabbitMQ -> `WaitlistMatchingWorker` -> SignalR + `email-delivery` -> `smtp4dev`; `aspire stop` cleanly afterward.
7. `docker compose -f docker-compose.yml config --quiet` and `docker build -t patientbooking-api:verify .` clean; clean Linux `dotnet/sdk:11.0` container check passes 0/0; 0 discard arms; 0 vulnerable packages; skills parity; pure LF.

---

## Completed Implementation & Empirical Results (filled at Phase 11 close-out)
**Shipped:** the slot waitlist (join, clinic list, own list, accept, leave), offers that expire, the workflow
outbox and inbox, the `WaitlistOfferReceived` hub event, and a cancellation email from both cancel routes.
Design: [ADR 014](../decisions/014-rabbitmq-waitlist-and-outbox-separation.md). Client contract:
[realtime.md](../realtime.md). Deploy runbook:
[deployment.md](../deployment.md#phase-11-waitlist-and-workflow-outbox).

**Results (`measured` unless marked):**

| Check | Result |
|---|---|
| Build | Release and Debug, 0 warnings, 0 errors |
| Format | `dotnet format --verify-no-changes` exit 0 |
| Vulnerable packages | 0 |
| OpenAPI | 3.2.0, 55 operations, 44 schemas, 0 unapproved breaking changes |
| Endpoint map | 55 routes, 0 unmarked |
| Migration | `20261222160124_AddWaitlistAndWorkflowOutbox`, additive, no pending model changes |
| Full suite | 535/535, 0 failed, 0 skipped (after the follow-up fixes) |
| Compose files | both pass `docker compose config` with placeholder variables |
| Commit | `bc8c692`, review fixes `0d91f3c`, follow-up fixes `f72d27a` |
| CI run | `51390498958`: `build` (535/535) and `deploy-staging` passed. `deploy-production` passed (2026-12-23, approved by JP) |
| Production migration | Applied by hand on 2026-12-24 after a `pg_dump` backup, confirmed in `__EFMigrationsHistory`. It ran after the deploy, so waitlist and cancellation routes had no tables in between |
| Image | `ghcr.io/gramnaster/patientbooking-api@sha256:02c6cbd32493cec9eb0187cb65e94df30456b58ee472300dc6319e1d8ab888a1` |
| Staging smoke (on `bc8c692`, not repeated) | `/health/ready` 200, `/api/clinic` 200, unauthenticated `/api/waitlist/mine` 401, OpenAPI 3.2.0 with 55 operations |
| Staging migration | Applied (`inferred`: the staging API starts only after the migrator exits 0) |

The waitlist flow was not exercised with a signed-in user on staging.

Not run: `aspire start` and `docker build` on the dev PC (the local TLS proxy breaks them), any dispatch latency
measurement (the under 50 ms target is unverified), and the failed-queue replay on a live broker.

**Where the code differs from the plan above:** decisions D1 to D12 in [phase-11-tasks.md](phase-11-tasks.md), plus:

- One heartbeat loop pulses the dispatcher workers, instead of a special worker 0.
- Payload bytes come from `Encoding.UTF8.GetBytes`, not `RecyclableMemoryStreamManager`. The payloads are small.
- Race tests hold a row lock instead of installing a PostgreSQL trigger.
- An offer email is dropped if its offer has already expired.

**Review fixes (`0d91f3c`):** accept claims only the offer it is booking. Deleted and unconfirmed accounts get no
cancellation or offer email, and deleted patients are hidden from the clinic list. The `waitlist:` idempotency-key
prefix is reserved. A concurrent double accept returns the same booking, and the overlap check reads one snapshot.
The matching worker serializes settlements and drains before closing. Only a broker outage stops the dispatcher,
and a row rejected 20 times is quarantined.

**Follow-up fixes (`f72d27a`):** a broker nack no longer counts toward quarantine. The row is deferred 30 seconds and
only an unroutable message counts. Accept takes an optional `offerExpiresAtUtc` and returns
`409 waitlist.offer-changed` when the open offer differs. Staff-created booking confirmations skip unconfirmed and
deleted accounts, so an unconfirmed walk-in gets no confirmation email. Tests now cover the exhausted-claim branch
and the delivery gate.

**After close-out (2026-12-24):** JP moved the signed-in staging waitlist smoke test into
[Phase 12](phase-12-tasks.md) (Task 13). Staging and production email moved from SendGrid, whose trial had ended, to
Resend; a resend-confirmation request returned 204 with no mail errors on both.

**Known gaps:**

- Email eligibility is checked when the message is queued. A queued email still sends if the account is deleted
  before delivery.
- A very large nacked backlog could still delay healthy outbox rows (`inferred`).
- The delivery gate tests do not prove that the consumer drains before it disposes its channel.
- An offer does not hold the slot. If someone books it first, accept returns `409 bookings.slot-unavailable`.
- A re-offer covers the window that was offered, so time left over from a longer freed slot is not offered again.
- A freed window that is partly rebooked, or overlaps a live offer, is not offered. It stays bookable.
- Hard-deleting a patient who holds a live offer means that slot is not offered to the next patient.
- A patient who is locked out when a slot is matched is skipped for that slot.
- If a blocking booking is cancelled between accept's overlap check and the entry's return to `Waiting`, the slot
  can stay unmatched (`inferred`).
- `InboxMessageConsumers` rows are never purged. Dispatched outbox rows are, after 7 days.
