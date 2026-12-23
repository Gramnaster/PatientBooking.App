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
- *Pending Phase 12 execution.*
