# Phase 11 Execution Plan: Slot Waitlist, Expiring Offers & Workflow Outbox

Companion to [phase-11.md](phase-11.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Priority order: **Correctness > Security > Performance > Simplicity**.
Where this file and `phase-11.md` disagree, this file wins; each difference is listed under "Decisions".

## Success criteria

1. A cancellation commits the booking change, its email, and `SlotOpened` together or not at all, including while RabbitMQ is stopped.
2. One freed slot never has two live offers, and an accept racing an expiry ends as exactly one of `Claimed` or `Expired`.
3. An ignored offer always expires and the next patient is matched, even if the process dies at any point after a commit.
4. The 50 existing operations are unchanged; the endpoint map reports 55 routes, 0 unmarked.
5. The `email-delivery` pipeline code is untouched and its tests still pass.
6. Every command in the `phase-11.md` verification gate passes, or is reported as not run with the reason.

## Decisions

D1 to D3 are defaults the spec left open. JP can veto them before Task 4 starts; Tasks 1 to 3 do not depend on them.

| # | Topic | Resolution |
|---|---|---|
| D1 | Does an offer hold the slot? | No. Anyone can still book it normally. If it is gone at accept time, the patient gets `409 bookings.slot-unavailable` and the entry returns to `Waiting`, keeping its place through `CreatedAtUtc`. A hold would need changes to every booking path and the GiST constraint. |
| D2 | Duration matching | An entry matches when its `DurationMinutes` fits inside the freed slot. The offer starts at the freed start and lasts the entry's duration. Leftover time stays open for ordinary booking. |
| D3 | Late slots | No offer is made when the slot starts within `OfferTtl`, so an offer never outlives its slot. |
| D4 | Expiry message | Staged as an `OutboxMessage` in the same transaction as the offer. The spec publishes it after commit, where a crash would leave an offer that never expires. |
| D5 | Matching the next patient | The `OfferExpired` handler stages a new `SlotOpened` in its own transaction, for the same reason. |
| D6 | Stale or early expiry | The payload carries the entry id and `OfferExpiresAtUtc`. A mismatch with the entry is acked as stale. An early arrival (clock skew) is staged again with `NextAttemptAtUtc = OfferExpiresAtUtc`. `OfferExpiresAtUtc` is always the authority. |
| D7 | Lock scope | The advisory lock key is clinic plus UTC date, not the exact slot, because different slots can overlap. Under it, matching rejects a slot that overlaps an active booking or a live offer. |
| D8 | Accept atomicity | `BookingPlacement` gains an in-transaction step that marks the entry `Claimed`. It reruns on every retry, because a retry clears the change tracker. |
| D9 | Retry limit and DLQ | Set as queue arguments on `waitlist-matching` (`x-delivery-limit`, dead-letter exchange and key, `at-least-once`, `reject-publish`), not as a broker policy. The queue is new, so this removes a manual step on each broker. Changing them later means replacing the queue. |
| D10 | Changing `OfferTtl` | The TTL is an immutable queue argument. The runbook must cover draining and deleting `waitlist-offer-expiry` before a changed value is deployed. |
| D11 | Deleted accounts and clinics | Matching skips deleted or locked patients and deleted clinics. `WaitlistEntry` cascades from `Patient` so it never blocks a hard delete, and restricts on `Clinic` like `Booking` does. |
| D12 | ADR number | `014`. `012` and `013` are taken, so Phases 12 and 13 move to `015` and `016`. |

New behavior to note: neither cancel handler sends a cancellation email today. Phase 11 adds one to both.

## Invariants for every task

- Work on `master`. Never stage `.claude/settings.local.json` or `.codex/config.toml`.
- LF line endings. `CURB0001` is fixed with the `curb.dll format` command recorded in [phase-10-tasks.md](phase-10-tasks.md).
- Wake the outbox only after `CommitAsync()` returns. No PII in workflow payloads, realtime contracts, or logs.
- Workers do not start in build-time OpenAPI or `--migrate` mode.
- The local TLS proxy breaks `aspire start` and `docker build` on this PC; use CI and staging for those checks.

## Tasks

### Task 1: Domain
- **Files:** `WaitlistStatus` and `OutboxTransport` enums (`Common/Enums`); `WaitlistEntry`, `WaitlistErrors`, `OutboxMessage`, `InboxMessageConsumer` (`Domain`); `WaitlistEntryTests`, `DomainPropertyTests`.
- **Transitions:** `Waiting -> Offered`; `Offered -> Claimed | Expired | Waiting`; `Waiting | Offered -> Cancelled`. Accept needs `now < OfferExpiresAtUtc`; expire needs `now >= OfferExpiresAtUtc`, so the two can never both be legal.
- **Verify:** build the tests project; run `*WaitlistEntryTests*`, `*DomainPropertyTests*`, `*ArchitectureTests*`.

### Task 2: Persistence
- **Files:** three configurations, both DbContext types, `PostgresErrorClassifier`, migration `AddWaitlistAndWorkflowOutbox`.
- **Constraints:** additive only; shadow `xmin` on `WaitlistEntry`; partial indexes from the spec; string-converted enums.
- **Verify:** `has-pending-model-changes` is clean; review the generated SQL script; `*ArchitectureTests*`.

### Task 3: Publisher and dispatcher
- **Files:** `IWorkflowCommandPublisher`, `IOutboxWakeUp`, `WaitlistOptions`, `RabbitMqWorkflowPublisher`, `WorkflowOutboxDispatcher`, `RabbitMqConnectionProvider` (consumer concurrency parameter), DI, `ServiceDefaultsExtensions`.
- **Constraints:** complete a row only after its broker confirm; a failed row records `LastError` and backs off; claim only `Transport = RabbitMq`, so Phase 12 can add Kafka rows safely.
- **Verify:** integration tests for dispatch, broker outage and recovery, and two competing workers without duplicates.

### Task 4: Slices and endpoints
- **Files:** `Features/Waitlist/` slices, `BookingPlacement`, both cancel handlers, five `IEndpoint` classes, `ApplicationModule`, `ApiJsonSerializerContext`.
- **Constraints:** patient routes scope by the caller's own `PatientId` and return 404 for another patient's entry; the staff list uses `AdminOrEmployee`.
- **Verify:** endpoint tests including cross-patient and cross-clinic access; OpenAPI check at 55 operations with no unapproved breaks.

### Task 5: Matching worker and realtime
- **Files:** `WaitlistMatchingWorker`, its handlers, `WaitlistOfferReceived` through the notifier, dispatch item, hub client, and Valkey backplane.
- **Constraints:** the inbox insert is the first statement in the transaction; ack only after commit; malformed payloads go straight to `waitlist-matching.failed`.
- **Verify:** the five integration groups in `phase-11.md`, section 3, item 5.

### Task 6: Docs and gate
- **Files:** ADR `014`, `docs/knowledge/rabbitmq-email-delivery.md`, `docs/realtime.md`, `docs/deployment.md`, the handoff, and the close-out section of `phase-11.md`.
- **For JP:** `AGENTS.md` is edit-protected, so its new text is handed over as a diff. Production deploy and `--migrate` need approval.
- **Verify:** the full gate in `phase-11.md`, section 4.
