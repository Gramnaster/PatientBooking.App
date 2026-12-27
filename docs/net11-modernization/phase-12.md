# Phase 12 - Apache Kafka 4.4 KRaft Event Streaming, Analytics & Offset-0 Replay

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## 1. Context & Settled Decisions
- **Why Kafka alongside RabbitMQ:** RabbitMQ deletes work commands once acked. Apache Kafka preserves an **immutable, partitioned (`ClinicId`), replayable log of domain facts** (`patientbooking.booking-events`) so independent consumer groups read history at their own pace and rebuild projections from offset 0.
- **Focused phase boundary:** Phase 12 delivers Kafka `4.4.0` KRaft, zero-PII CloudEvents contracts, dual consumer groups, offset-0 replay, and the hand-written Dokploy Compose Kafka addition. Cross-cutting black-box HTTP conformance tests, `PublishReadyToRun` container tuning, full-stack `k6` load/RAM gates, and the `IndustrialHinterlands.App` transfer playbook live in [phase-13.md](phase-13.md) so Phase 12 stays tightly scoped within one session.
- **Zero PII on Kafka (hard invariant):** Immutable Kafka logs never carry PII (only `eventId`, `eventType`, `schemaVersion`, `occurredAtUtc`, `clinicId`, `bookingId`, `durationMinutes`, `feeTotal`, `waitTimeSeconds`, `statusFrom`, `statusTo`). Account deletion remains clean without log-tombstone machinery.
- **CloudEvents-style versioned JSON + Zstd + CI schema test:** Broad cross-team interoperability paired with `CompressionType.Zstd`, `LingerMs = 5`, `BatchSize = 65536`, and `[JsonSerializable]` UTF-8 serialization via Phase 9's `RecyclableMemoryStreamManager`.
- **Production `apache/kafka:4.4.0` KRaft (NOT dev-only `confluent-local`) (`measured` 2026-12-19):** `Aspire.Hosting.Kafka 17.0.2` defaults to `confluentinc/confluent-local:8.4.0` + `kafbat/kafka-ui:1.5.0` for local Aspire runs. For Dokploy Compose (hand-written per ADR 008 Option C), run official **`apache/kafka:4.4.0`** (KRaft-only, zero ZooKeeper) with bounded retention (`168h` / `1 GiB`), heap `-Xmx512M -Xms256M`, named `kafka-data` volume, and zero public `9092` exposure; keep `kafbat/kafka-ui` strictly local.

## 2. Target Metrics
- **Packages (verified from NuGet `.nuspec` 2026-12-19; re-check patches at Phase 12 start):**
  - `Aspire.Hosting.Kafka` (`17.0.2`) in `PatientBooking.AppHost`
  - `Aspire.Confluent.Kafka` (`17.0.2`, native **`net11.0`** target, `measured`) in `PatientBooking.Api.Infrastructure`
  - `Confluent.Kafka` (`2.16.0` or transitive pin matching `Aspire.Confluent.Kafka`)
  - `Testcontainers.Kafka` (`4.17.0`) in `PatientBooking.Api.Tests`
- **REST Surface:** 55 existing routes stay byte-identical + **1** new explicitly authorized read endpoint -> **56** total (0 unmarked):
  - `GET /api/clinic/{clinicId}/analytics?from=yyyy-MM-dd&to=yyyy-MM-dd` (`AdminOrEmployee`, fast composite-PK range read on `ClinicDailyMetrics`)

## 3. Planned Changes

1. **Outbox Event Emission & Schema Contracts (`Domain` + `Application`):**
   - Reuse Phase 11's `OutboxMessage` with `Transport = OutboxTransport.Kafka`, `Destination = "patientbooking.booking-events"`, `MessageKey = clinicId.ToString(CultureInfo.InvariantCulture)`, and `TraceParent = Activity.Current?.Id`.
   - Define immutable zero-PII event contracts (`booking.created.v1`, `booking.checked-in.v1`, `booking.consultation-started.v1`, `booking.completed.v1`, `booking.cancelled.v1`, `booking.no-show.v1`) serialized via `[JsonSerializable]`.
   - Stage one `OutboxMessage` inside each committed booking transition (`BookingPlacement`, `CancelBooking`, `CancelClinicBooking`, `CheckInBooking`, `StartConsultation`, `CompleteBooking`, `MarkNoShow`) and pulse `IOutboxWakeUp.NotifyKafka()` strictly post-commit (`AfterCommit`).
   - Commit JSON Schema files under `docs/schemas/booking-events/` and add zero-Docker tests validating every serialized event against its schema and asserting zero PII property names (`email`, `firstName`, `lastName`, `phone`, `medicalRecordNumber`, `dateOfBirth`).

2. **Materialized Read Model & Claim-First Idempotency Migration (`Infrastructure`):**
   - Add `ClinicDailyMetrics` (`ClinicId`, `DateUtc`, `CreatedCount`, `CheckedInCount`, `CompletedCount`, `CancelledCount`, `NoShowCount`, `TotalWaitSeconds`, `WaitSampleCount`, `ConfirmedRevenue`, `UpdatedAtUtc`, composite PK `(ClinicId, DateUtc)`) and `ProcessedKafkaEvent` (composite PK `(ConsumerGroup, EventId)`).
   - Generate additive migration `AddKafkaAnalyticsReadModels`.

3. **Kafka Producer, Low-Latency Dispatcher & Dual Consumer Groups (`Infrastructure` + `Api`):**
   - Register via `Aspire.Confluent.Kafka 17.0.2`: `AddKafkaProducer<string, byte[]>` (`Acks = Acks.All`, `EnableIdempotence = true`, `CompressionType = CompressionType.Zstd`, `LingerMs = 5`, `BatchSize = 65536`) and keyed consumers (`EnableAutoCommit = false`).
   - Add `KafkaOutboxDispatcher` reusing Phase 11's pool-aware worker cap, cascading wakeups, `FOR UPDATE SKIP LOCKED` claiming, `ANY(@processedIds)` single-round-trip completion, and CloudEvents + W3C `traceparent` Kafka headers.
   - Add `ClinicAnalyticsProjectorWorker` (group `analytics-projector`): drain available consumer batches and run a **claim-first PK-locked `INSERT INTO "ProcessedKafkaEvents" ... ON CONFLICT DO NOTHING RETURNING "EventId"`** followed by a **single-round-trip `unnest(...)` set-based `INSERT INTO "ClinicDailyMetrics" ... ON CONFLICT ("ClinicId", "DateUtc") DO UPDATE`** (aggregating only newly claimed events in one transaction per batch), manually commit Kafka offsets after DB commit, then push live `ClinicKpiTickDto` over SignalR MessagePack.
   - Add `ClinicSlaMonitorWorker` (group `sla-monitor`): independent consumer group with bounded per-`ClinicId` in-memory sliding window pushing `ClinicSlaAlertDto` to `admins` over SignalR MessagePack (manual offset commit, zero extra DB tables).
   - **Broker-down resilience:** `api` starts and serves HTTP bookings while Kafka is down (`kafka: condition: service_started`); events queue in `OutboxMessages` and flush on recovery.
   - Emit `ActivitySource("PatientBooking.Kafka")` spans linked via `traceparent` headers (register in `ServiceDefaultsExtensions.cs`).

4. **Read Endpoint (`Application` + `Api`):**
   - Add vertical slice `Features/Analytics/GetClinicAnalytics/` (using `Dapper.AOT` range scan + `ApiJsonSerializerContext`) and `IEndpoint` under `PatientBooking.Api/Features/Analytics/`.

5. **Aspire `AppHost` & Hand-Written Dokploy Compose Update (Approval Gate):**
   - Add `Aspire.Hosting.Kafka 17.0.2` (`.WithKafkaUI()`) to `PatientBooking.AppHost/AppHost.cs` (no `WaitFor(kafka)` on `api`, preserving broker-down resilience).
   - Update `docker/dev.compose.yaml` with local Kafka if desired, and present the exact hand-written diff adding official `apache/kafka:4.4.0` KRaft (bounded `168h` / `1 GiB` retention, `-Xmx512M -Xms256M`, `kafka-data` volume, zero public `9092`, `api` depending on `kafka: service_started`) to root `docker-compose.yml`, **stopping for JP's approval** before overwriting root `docker-compose.yml`.

6. **Kafka Integration Tests & Docs:**
   - Integration tests (`Testcontainers.PostgreSql` + `Testcontainers.Kafka` + `Testcontainers.Redis` + `WebApplicationFactory`):
     1. Full lifecycle (`Create -> CheckIn -> Start -> Complete` + `Cancel`): `GET /api/clinic/{id}/analytics` returns exact counts, average wait time, and revenue; SignalR MessagePack client receives live `ClinicKpiTickDto`.
     2. Duplicate Kafka delivery (re-published `eventId`) ignored idempotently via claim-first `ProcessedKafkaEvent` (`ON CONFLICT DO NOTHING`) with zero double-counting.
     3. Out-of-order / multi-batch replay produces identical totals in `ClinicDailyMetrics`.
     4. SLA breach triggers `ClinicSlaAlertDto` to `admins` over SignalR MessagePack from `sla-monitor`.
     5. **Offset-0 Replay test:** truncate `ClinicDailyMetrics` and `ProcessedKafkaEvent` (`analytics-projector`), seek consumer group to `Offset.Beginning`, replay `patientbooking.booking-events`, and assert exact bit-for-bit metric equality.
     6. Broker-down resilience: HTTP booking succeeds while Kafka is down, outbox retains rows, and dispatcher flushes on recovery.
   - Write ADR `015` (`015-kafka-cloudevents-json-and-replay.md`); update `AGENTS.md`, `docs/deployment.md`, and `docs/net11-modernization-handoff.md`.

## 4. Verification Gate (Phase 12)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
4. `dotnet test PatientBooking.App.slnx` -> all prior tests + `ArchUnitNET` + `Verify.XunitV3` + JSON Schema/zero-PII + Kafka dual-consumer, claim-first idempotency, SLA, and offset-0 replay tests green.
5. Navigator: `get_endpoint_map` -> **56** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
6. `/openapi/v1.json` -> `3.2.0`, 56 operations; stop `PatientBooking.Api.exe`.
7. Aspire local smoke (`aspire start --non-interactive --isolated`): full stack (`postgres`, `valkey`, `rabbitmq`, `kafka`, `kafka-ui`, `smtp4dev`, `api`) boots; correlated traces span HTTP -> Valkey -> Postgres -> RabbitMQ -> Kafka -> SignalR; `aspire stop` cleanly afterward.
8. Approved root `docker-compose.yml` passes `docker compose -f docker-compose.yml config --quiet` and `docker build -t patientbooking-api:verify .` (no public `5432`, `6379`, `5672`, or `9092`); clean Linux `dotnet/sdk:11.0` container check passes 0/0; 0 discard arms; 0 vulnerable packages; skills parity; pure LF.

---

## Completed Implementation & Empirical Results (filled at Phase 12 close-out)
Recorded 2026-12-26 on uncommitted code over `ad97baf`. The pipeline is built and tested locally. On 2026-12-27 JP approved
D1 (retention), D3 (SLA), one replica and the Kafka service in both Compose files (ADR 015). The same day `b9c693e` went live
on staging and production (CI run `52077627788`) and JP had the production migration applied. Raw output is in `artifacts/phase-12/evidence/` (gitignored).

### What was built

- Six booking events, staged in the booking's own transaction, with JSON Schemas in `docs/schemas/booking-events/`.
- `KafkaOutboxDispatcher` relays them to Kafka. `ClinicAnalyticsProjectorWorker` projects them into `ClinicDailyMetrics`,
  and staff receive a `ClinicKpiTick` after the commit.
- `GET /api/clinic/{clinicId}/analytics` is the authoritative read and the only new route.
- `ClinicSlaMonitorWorker` sends Admins one `ClinicSlaAlert` per clinic and 15-minute window when the average wait in it is
  over 30 minutes. Both numbers are settings (`ClinicSla`). The alert has no personal data and works over JSON and MessagePack.
- The replay rehearsal refuses, before it writes anything, when a partition no longer starts at offset 0 or the topic holds
  fewer records than the claimed event ids. Passing does not prove the history is complete: duplicate records can hide a gap,
  and an empty target has no claims to compare with.
- The AppHost and both Compose files set the topic to no time limit and 1 GiB per partition.
- A Phase 9 cache defect found by the suite is fixed: a clinic that came back could still answer 404 for up to 2 minutes.
- Migration `AddKafkaAnalyticsReadModels` adds two tables and replaces the pending index on `OutboxMessages`. The swap
  locks that table until the migration commits, so booking changes can pause.
- Without `ConnectionStrings:kafka` nothing is sent or projected. Each booking change still writes an outbox row that
  stays unsent and is not purged, and completing a booking runs one extra fee query.

### Changes from the plan

[phase-12-tasks.md](phase-12-tasks.md) overrides the sections above.

- `Confluent.Kafka` is used directly, not `Aspire.Confluent.Kafka` (ADR 015).
- No `Dapper.AOT`. The endpoint reads through an Npgsql read store.
- The SLA is a live alert only. No breach is stored in `ClinicDailyMetrics` or returned by the endpoint.
- A full rebuild works only while Kafka still holds every event, and 1 GiB per partition can end that.

### Invariants

| Invariant | Code | Tests |
|---|---|---|
| A committed booking change produces its event | `BookingPlacement`, `BookingCancellation`, `BookingTransition`, `KafkaOutboxDispatcher` | `BookingEventStagingTests`, `KafkaOutboxDispatcherTests`, `KafkaPipelineTests` |
| A rolled-back change shows nothing | Event row in the same transaction, notify after commit | `BookingEventStagingTests`, `SignalRClinicOpsResilienceTests.RolledBackBooking_SendsNoHubEvent` |
| Claim and projection commit or roll back together | `ClinicMetricsProjectionStore.ApplyAsync` | `ClinicMetricsProjectionStoreTests`, projector test with a failing database |
| Offsets follow the database commit, and redelivery changes nothing | `ClinicAnalyticsProjectorWorker.ProjectAsync`, `CommitOffsets` | Projector tests: failing tick, two workers, failing database |
| A failed tick cannot undo, stop or repeat the projection | Tick sent after `ApplyAsync` | Projector test with a failing tick and a restart |
| Ticks may be lost, HTTP is authoritative | `docs/realtime.md` | `ClinicAnalyticsEndpointTests` |
| While the monitor keeps running, one alert per clinic and window, none at exactly the limit. A restart can repeat, delay or lose one (ADR 015) | `ClinicWaitWindow`, `ClinicSlaMonitorWorker` | `ClinicWaitWindowTests`, `ClinicSlaMonitorWorkerTests`, `SignalRClinicOpsTests` |
| No rebuild when a partition start is missing or records are fewer than claims | `ReplayRehearsal` | `AnalyticsReplayRehearsalTests` |

`read_committed` does not apply, because no Kafka transactions are used.

### Verification (`measured`)

| Check | Result |
|---|---|
| Debug and Release builds | 0 warnings, 0 errors each |
| `dotnet format --verify-no-changes` | Exit 0 |
| `check_openapi.py` | Passed: 56 operations, 46 schemas |
| Endpoint map | 56 routes, 0 unmarked |
| Anti-pattern scan | 0 high, 0 AP009 |
| Pending model changes | None |
| Full test suite, one run on the final code | **664 of 664 passed** in 18m 07s |
| Injected faults: self-assigned partitions, ignored claims, skipped offset commit | Each made its test fail, then was reverted and compared by hash |
| Two-worker projector test, 300 repeats | 300 passed. Only clinic cache code and its tests changed afterwards. |
| Injected SLA monitor faults, 5 kinds | Each made at least one test fail, then was reverted and compared by hash |
| Replay rehearsal | Seeded, fully retained topic rebuilt to equal metrics. The unsafe target was refused. |
| Docker volumes around the last suite run | 100 before, 100 after. Other projects run containers on this PC. |

**Failures found and fixed**

- **Stale 404 (product defect, Phase 9).** `ClinicOutputCachePolicyTests.GetClinic_NotFoundThenAppears_IsVisibleImmediately`
  failed once in a full run. The "do not store" flags were added with `|=` to a value that starts as null, so they were never
  set. Every not-found read was cached and then removed, and the removal could run before HybridCache's background Valkey
  write. The flags are now set and the removal is gone. `ClinicNotFoundCachingTests` failed on the old code and passes now.
- **Kafka topic readiness (test).** The first 300 repeats had 5 failures. The Kafka client reported an unknown partition
  before its metadata listed the new topic. The wait now treats that like a partition whose leader is still starting.
- **Cancelled first caller (test).** `ClinicCacheStampedeTests` counted 2 queries when the first caller was cancelled while
  alone. The repeat query is correct then, so the test now makes sure the others have joined first.
- **Commit fault hit the wrong commits (test).** The interceptor also failed the outbox dispatchers' commits.
- One `ValkeyOutage` failure in an early run had a taken host port, probably from a parallel test process (`inferred`).

### Closing review (2026-12-26)

Astra and Neon both reviewed the final code diff. Opus returned HANDOFF with no blocking code defect. Its corrections to this
file, ADR 015, `docs/realtime.md` and lesson 91 were applied afterwards. No code changed after the review.

Known limits:

- The topic is created with one replica everywhere, and an outbox row counts as sent once the broker acknowledges it. Losing
  that replica loses those events. JP accepted this on 2026-12-27.
- The default SLA limits are active wherever Kafka is configured.
- The SLA monitor commits offsets when it alerts or when the topic is idle for 20 ms. A long unbroken stream delays the commit.
- The dispatcher checks the payload's event id against the row, but not the topic, clinic key or event type. The only writer
  builds them all from the same booking.
- The Kafka consumers hold thread pool threads while they wait. The cost was not measured.

Two simultaneous changes to one booking cannot both stage an event, because `Booking` has an `xmin` concurrency token and
the event is saved in the same transaction (`inferred` from the configuration, no direct test).

### Not verified

- Not-found clinic reads that overlap, and a cache server that throws during one. The tests cover sequential reads.
- `aspire start` smoke run, `docker build` and the clean Linux SDK build. Package restore inside Docker fails on this PC.
- The `docs/deployment.md` runbook for this phase, including the metrics backup and restore.
- The signed-in waitlist smoke test on staging, which needs a patient login. The analytics smoke passed there on 2026-12-27.
- A real booking event through Kafka on production. The topic and consumer are up, but no booking has been made since the deploy.
- A commit refused by a real broker. A test that throws before the commit leaves the same uncommitted offset.
