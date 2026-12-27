# Phase 12 Design: Booking Events, Kafka Relay and Clinic Metrics

Task 2 output for [phase-12-tasks.md](phase-12-tasks.md). D1 and D3 have local defaults, listed at the end.

## Event contract

One record, `BookingEvent`, with six event types. Null properties are omitted. It is serialized with a
source-generated context that uses string enums and strict required members, like `WorkflowJsonContext`.

| Property | created | checked-in | consultation-started | completed | cancelled | no-show |
|---|---|---|---|---|---|---|
| `eventId`, `eventType`, `schemaVersion` (1), `occurredAtUtc`, `clinicId`, `bookingId` | yes | yes | yes | yes | yes | yes |
| `statusFrom` | - | Scheduled | CheckedIn | InConsultation | Scheduled | Scheduled |
| `statusTo` | Scheduled | CheckedIn | InConsultation | Completed | Cancelled | NoShow |
| `durationMinutes` | yes | - | - | yes | - | - |
| `feeTotal` | yes | - | - | yes | - | - |
| `waitTimeSeconds` | - | - | yes | - | - | - |

- Types are `booking.<name>.v1`. Each has a schema in `docs/schemas/booking-events/` with
  `additionalProperties: false`, so a new property fails the test until someone adds it on purpose.
- `eventId` is the `OutboxMessage.Id`. `occurredAtUtc` is the same `now` the transition stores.
- `durationMinutes` is the booked duration, not the actual one. `feeTotal` sums `BookingLineItem.Price` in PHP with at
  most two decimals. `waitTimeSeconds` is `ConsultationStartedAtUtc - CheckedInAtUtc`, whole seconds, never below 0, and
  omitted when there is no check-in time. The schema descriptions say all of this.
- Delivery is at least once. Consumers deduplicate by `eventId` and must not rely on order, even within one clinic.
- Kafka key: `clinicId` as invariant text. Headers follow the CloudEvents Kafka binary binding: `ce_specversion`,
  `ce_id`, `ce_type`, `ce_source` (`/patientbooking/bookings`), `ce_time`, `content-type`, plus `traceparent`.
- Events carry no direct identifiers: no name, contact, birth date, record number or patient id. `bookingId` with a time
  and fee is still pseudonymous data.

## Staging

- `BookingPlacement.InsertAsync`: add the row after the first save (which assigns `booking.Id`). The second save now
  always runs, whether or not the patient has a mail address. `NotifyKafka()` runs after `CommitAsync`. An idempotent
  replay never reaches this code. A rolled-back attempt drops its row.
- `BookingCancellation.CancelAsync` and `BookingTransition.ApplyAsync`: add the row before the existing single save,
  then `NotifyKafka()`. Completion reads the fee sum with one query, because line items are not loaded there.
- Double transitions are already stopped by the status guard and the `xmin` token, so one transition gives one event.

## Tables (migration `AddKafkaAnalyticsReadModels`)

```sql
CREATE TABLE "ClinicDailyMetrics" (
    "ClinicId" integer NOT NULL,
    "DateUtc" date NOT NULL,
    "CreatedCount" integer NOT NULL,
    "CheckedInCount" integer NOT NULL,
    "CompletedCount" integer NOT NULL,
    "CancelledCount" integer NOT NULL,
    "NoShowCount" integer NOT NULL,
    "TotalWaitSeconds" bigint NOT NULL,
    "WaitSampleCount" integer NOT NULL,
    "ConfirmedRevenue" numeric(18,2) NOT NULL,
    "UpdatedAtUtc" timestamptz NOT NULL,
    PRIMARY KEY ("ClinicId", "DateUtc")
);
CREATE TABLE "ProcessedKafkaEvents" (
    "ConsumerGroup" varchar(64) NOT NULL,
    "EventId" uuid NOT NULL,
    "ProcessedAtUtc" timestamptz NOT NULL,
    PRIMARY KEY ("ConsumerGroup", "EventId")
);
```

- `UpdatedAtUtc` holds the latest `occurredAtUtc` applied (`GREATEST` on conflict), not the wall clock, so a replay in
  any order gives identical rows including this column.
- No foreign key to `Clinics`, so replay cannot fail on old data.
- `ProcessedKafkaEvents` is never purged. Purging would let an offset reset double-count.
- Index change (the one non-additive step; `Down` restores the old index): the pending outbox index covers only `CreatedAtUtc`. While Kafka is off, unsent Kafka rows pile
  up inside it and every RabbitMQ claim reads past them. Replace it with `("Transport", "CreatedAtUtc")
  WHERE "DispatchedAtUtc" IS NULL`.

## Relay

- `KafkaOutboxDispatcher` copies `WorkflowOutboxDispatcher`: pulse plus 5 s heartbeat, capped workers,
  `FOR UPDATE SKIP LOCKED` on `"Transport" = 'Kafka'`. It produces never-rejected rows concurrently, waits for all of
  them, then sends previously rejected rows one at a time, and marks only confirmed rows. The round ends at the first
  deferred error, so 20 single sends cannot each wait 10 s with the transaction open.
  Only message-specific errors (too large, invalid record) count toward the 20-attempt quarantine. Timeouts, transport,
  missing topic, authorization, too few replicas and fatal producer errors defer 10 s without counting. A payload the relay
  cannot parse counts and must not fail its batch. The broker answers `InvalidRecord` for every record in a rejected
  batch, so a good row may collect one count. Good rows then recover on their next attempt.
  Each send result is inspected on its own. One Kafka worker per instance, so an outage cannot drain the shared pool and no
  other worker can share a batch with a single send.
  Purging stays in the RabbitMQ dispatcher, which already covers all dispatched rows.
- Producer: `Acks.All`, idempotent, Zstd, `LingerMs` 5, `BatchSize` 65536, message timeout 10 s, so a batch holds its
  row locks and connection for a bounded time.
- An idempotent librdkafka producer can hit a fatal error and must then be rebuilt. A consumer cannot be reused after
  `Close`. `Aspire.Confluent.Kafka` registers both as singletons, so this phase uses `Confluent.Kafka` builders directly
  held in worker fields and leaves the Aspire client package out. `Aspire.Hosting.Kafka` stays in the AppHost.
  Disposing a producer leaves its unfinished `ProduceAsync` tasks pending forever, even after a short `Flush`. Each send
  therefore gets a token that cancels a few seconds after the message timeout, which does end the task. On rebuild the new
  producer is swapped in and the old one is disposed only after its sends have ended.
- Nothing is produced before ensure-topic has succeeded. Relay and projector share that step (3 partitions, `cleanup.policy=delete`, "already exists" is success).
  Retention comes from optional config. When unset, the broker default applies (normally 7 days), and changing config later
  does not alter an existing topic. So no persistent broker is created before D1. `retention.bytes` is per partition, so
  1 GiB means up to 3 GiB for the topic. The Kafka timestamp stays at its default, because `occurredAtUtc` could expire a
  delayed event early.
- With no `ConnectionStrings:kafka`, no producer, dispatcher or consumer is registered and rows wait in the outbox. The
  same holds for build-time OpenAPI and `--migrate`. `/health/ready` never checks Kafka.

## Projector (group `analytics-projector`)

Auto-commit off, `AutoOffsetReset.Earliest`. Each round drains up to 500 messages, then:

1. Parse and validate (known type and version, positive ids, UTC instant, required fields, non-negative amounts that fit
   the columns, at most two decimals), ignoring unknown properties. Anything a database constraint would reject must be
   caught here, or the same batch would fail forever. A
   bad message is logged by topic, partition and offset only, then skipped and never claimed, so an offset reset can
   recover it. Keys and values are consumed as bytes, so no deserializer can throw. The group name is a constant,
   because a renamed group would count everything twice. On assignment, a committed offset below the partition's earliest
   offset is logged as an error, because those records are gone. Collapse the batch to one event per `eventId`.
2. In one READ COMMITTED transaction, claim the distinct ids in sorted order:

   ```sql
   INSERT INTO "ProcessedKafkaEvents" ("ConsumerGroup", "EventId", "ProcessedAtUtc")
   SELECT @group, id, @now FROM unnest(@ids) AS t(id) ORDER BY id
   ON CONFLICT DO NOTHING RETURNING "EventId";
   ```

3. Aggregate only the returned ids by clinic and UTC date, then upsert with one `unnest(...)` statement ordered by
   `(ClinicId, DateUtc)` that adds to the counters and returns the new totals. Sorted order in both statements prevents
   deadlocks between instances during a rebalance.
4. Commit the database, push the KPI tick, then commit offsets (highest offset + 1 per partition, also when every message
   was bad). The tick goes first because a redelivered batch changes no row and would never send it (round 7). Publishing
   only writes to a bounded queue, so no failure is expected. If it throws anyway, the metrics are already stored and the
   offsets are not. The worker waits 5 seconds and reads the batch again, the claims drop it, and that one tick is lost.

A crash between the two commits redelivers the batch, and the claim drops it. On a database error the worker closes the
consumer without committing offsets, waits, and reopens from the committed position. Kafka errors, including a failed offset
commit, take the same path, because an unhandled `BackgroundService` exception would stop the host.

`ClinicKpiTickDto` carries the row's absolute totals, never deltas, so a lost or reordered tick does no harm. Clients read
totals from the endpoint on connect and reconnect. Ticks go to `admins` and
the clinic's group, and only for the current UTC date, so a replay does not flood clients.

Event to column mapping, by the UTC date of `occurredAtUtc`:

| Event | Adds |
|---|---|
| created | `CreatedCount` 1 |
| checked-in | `CheckedInCount` 1 |
| consultation-started | `TotalWaitSeconds` and `WaitSampleCount` 1, only when `waitTimeSeconds` is present |
| completed | `CompletedCount` 1, `ConfirmedRevenue` += `feeTotal` (required here) |
| cancelled | `CancelledCount` 1 |
| no-show | `NoShowCount` 1 |

A completed event without `feeTotal`, or a status pair that does not match `eventType`, is invalid. `feeTotal` on a
created event never counts as revenue.

## Replay runbook

Totals are partial while a replay runs.

1. Stop every api instance and confirm the group has no members.
2. Stop here if any partition's earliest offset is not 0, or if the topic has fewer records than the group has claims. This
   is only an early check: duplicates can hide missing events.
3. Copy `ClinicDailyMetrics` and the group's claims to backup tables.
4. Reset the group to earliest with `kafka-consumer-groups.sh --execute` and confirm the new offsets. The claims still drop
   every event, so stopping here changes nothing.
5. Delete the metrics and the group's claims in one transaction, then start the api.
6. At zero lag, confirm that every backed-up claim id exists again, then drop the backups.
7. If an id is missing, stop the api, reset to earliest again, restore both tables in one transaction and start. The
   restored claims drop the old events and newer ones are counted.

The replay was rehearsed on 2026-12-25 with a disposable topic, group and two databases (`AnalyticsReplayRehearsalTests`,
figures in [phase-12.md](phase-12.md)). That topic still held every event. Kafka alone cannot rebuild events it has already
expired, so what a real replay can cover depends on D1. The shell commands and the backup and restore steps have not been
run on a server.

## Read endpoint

`GET /api/clinic/{clinicId}/analytics?from&to`, `AdminOrEmployee`, limited to the employee's own clinic. Range rule D9. Unknown clinic gives 404. It returns
range totals and one entry per day that has data, with an average wait that is null when there are no samples.

## Local defaults

JP delegated both choices for local work on 2026-12-26. They are not production policy.
[ADR 015](../decisions/015-kafka-cloudevents-json-and-replay.md) lists their limits.

- **D1 retention.** `retention.ms=-1` with 1 GiB per partition, set by the AppHost. Staging and production still need a value.
- **D3 wait alert.** Admins are alerted when a clinic's average wait over the last 15 minutes exceeds 30 minutes, at most
  once per clinic per window.

## Spike results

`measured` on 2026-12-24 with Confluent.Kafka 2.16.0 and `apache/kafka:4.4.0`:

| Case | Result |
|---|---|
| Message too large (producer or broker limit) | `MsgSizeTooLarge`, other records in the batch succeed |
| Invalid record in a batch | `InvalidRecord` for the whole batch |
| Unknown topic, 10 s message timeout | `Local_MsgTimedOut` (`UnknownTopicOrPart` after 30 s with a longer timeout) |
| Broker stopped | `Local_MsgTimedOut` after 10 s, not fatal |
| Broker stopped and started | Same address, and the same producer recovers |
| Producer disposed with sends in flight | The tasks never complete; a cancelled token ends them |

A missing topic looks like a timeout, so the relay runs the ensure-topic step again after a failed batch.

## Known limits

- Metrics start at deployment, so an older booking can count as completed without a created count. Days are UTC.
- An event is missing from the metrics if Kafka deletes it before it is read, the broker loses its storage, the relay
  quarantines it, or the projector skips it as invalid. The last two write an error log.
- If the broker loses its storage, clear `DispatchedAtUtc` on the Kafka rows still in the outbox (7 days) to send them
  again with the same ids.
- KPI ticks carry revenue to admins and the clinic's assigned employees, the same people the endpoint allows.

## Review result

2026-12-24, `critical` panel, three rounds: **incomplete**. Astra reviewed the third round and Opus gave the verdict; the
accepted corrections are included above. Neon was held on its weekly quota (resets 2026-12-27 00:38 UTC), so the dual review
is still owed before anything is committed. Opus also suggested a Kafka data volume in the AppHost. The task plan forbids one
before D1, so it waits.

A fourth `critical` round on the Task 3 code ran at about 12:20 UTC the same day. No external reviewer was available (Astra's
quota check failed, Neon was on hold). Opus accepted Task 3 with corrections, now applied, and allowed Task 4 to start. This
round does not count as a dual review either.

Later rounds the same day, all `critical`, none with an external reviewer, so each is Opus's single assessment:

| Round | Scope | Result |
|---|---|---|
| 5 | Task 4 | Failed without a verdict |
| 6, 14:21 UTC | Tasks 3 and 4 | Correct on the evidence given. Task 5 may start |
| 7, about 14:40 UTC | Task 5 and the Task 6 plan | Task 5 correct after one small fix, applied. Task 6 may be written with corrections, applied, including the tick order above. Astra's quota check failed with `ValueError`, Neon's timed out |

Round 6 asked who can change a booking's status. `measured`: `Booking.Create` is called only from `BookingPlacement`, `Cancel`
only from `BookingCancellation`, the other transitions only through `BookingTransition`, and nothing bulk-updates `Status`.
