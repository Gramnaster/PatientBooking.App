# Phase 10 - Clinic Operations Lifecycle, Partial GiST Slots & SignalR 11 + MessagePack (+ Valkey Backplane)

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## 1. Context & Settled Decisions
- **Why SignalR + MessagePack belongs here:** Real clinic operations transition bookings through `Scheduled -> CheckedIn -> InConsultation -> Completed` (plus `Cancelled` and `NoShow`) and stream live clinic slot grids and patient queue positions. With Phase 9 already done, `/hubs/clinic-ops` immediately inherits `HybridCache` clinic schedules, `Dapper.AOT` / `NpgsqlBatch` board queries, HTTP `JsonSerializerContext`, and Phase 9's Valkey instance as an optional multi-instance SignalR backplane.
- **Empirically proven PostgreSQL range-overlap design (`measured` on `postgres:18.7-alpine`):**
  - PG 18 `UNIQUE (clinic_id, period WITHOUT OVERLAPS) WHERE (deleted_at_utc IS NULL)` fails with `42601`, so soft-deleted bookings require partial GiST exclusion.
  - `GENERATED ALWAYS AS (tstzrange(start, start + make_interval(mins => duration), '[)')) STORED` fails with `42P17` because `timestamptz + interval` is `STABLE`.
  - **Verified solution:** Store **`AppointmentStartUtc` and `AppointmentEndUtc`** (pure UTC `DateTimeOffset` in Domain, zero `NpgsqlTypes` in Domain), compute `AppointmentEndUtc = AppointmentStartUtc.AddMinutes(durationMinutes)` in `Booking.Create` (default `30` when omitted for full backward compatibility), and generate:
    `"AppointmentPeriod" tstzrange GENERATED ALWAYS AS (tstzrange("AppointmentStartUtc", "AppointmentEndUtc", '[)')) STORED`
    with `CREATE EXTENSION IF NOT EXISTS btree_gist;` + `CONSTRAINT "EX_Bookings_ClinicId_AppointmentPeriod" EXCLUDE USING gist ("ClinicId" WITH =, "AppointmentPeriod" WITH &&) WHERE ("DeletedAtUtc" IS NULL)`.
  - Verified live: overlap throws **`23P01` (`exclusion_violation`)**, adjacent `[10:30, 11:00)` succeeds, and soft-delete frees the slot immediately.
- **Native `.NET 11.0.1` SignalR features (zero redundant custom plumbing, `measured`):**
  - Enable **`CloseOnAuthenticationExpiration = true`**, **`EnableAuthenticationRefresh = true`**, **`OnAuthenticationRefresh`** (verifying matching subject + active non-deleted DB user via Phase 9's compiled query), **`Hub.OnAuthenticationRefreshedAsync()`**, and **`AllowStatefulReconnects = true`**.
  - **Zero custom OTel `url.query` redaction processor:** Live `.NET 11.0.1` probe proved native `Microsoft.AspNetCore` already emits `url.query = access_token=REDACTED&...`. Keep a regression test + Serilog/Traefik log check.
  - Keep a tiny (~30-line) `UserConnectionRegistry` only for instant mid-token abort on `DeleteEmployee`, `DeleteAccount`, `DeleteUser`, and `RevokeSession`.
  - Use a bounded **`Channel<RealtimeDispatchItem>`** (`FullMode = DropOldest` or bounded non-blocking enqueue) so slow SignalR clients or backplane hiccups NEVER stall HTTP write latency.

## 2. Target Metrics
- **Packages (verified from NuGet `.nuspec` 2026-12-19; re-check patches at Phase 10 start):**
  - `Microsoft.AspNetCore.SignalR.Protocols.MessagePack` (`11.0.1`)
  - `Microsoft.AspNetCore.SignalR.StackExchangeRedis` (`11.0.1`, conditional multi-instance backplane against Phase 9's Valkey instance; align `MessagePack` transitive pin cleanly in `Directory.Packages.props`)
  - `Microsoft.AspNetCore.SignalR.Client` (`11.0.1`, tests)
- **REST Surface:** 45 existing routes stay byte-identical + **5** new explicitly authorized staff routes (`AdminOrEmployee`) -> **50** total (0 unmarked):
  - `POST /api/clinic/{clinicId}/booking/{bookingId}/check-in`
  - `POST /api/clinic/{clinicId}/booking/{bookingId}/start`
  - `POST /api/clinic/{clinicId}/booking/{bookingId}/complete`
  - `POST /api/clinic/{clinicId}/booking/{bookingId}/no-show`
  - `GET /api/clinic/{clinicId}/board?date=yyyy-MM-dd` (non-PII operational slot grid + queue positions via `Dapper.AOT` + `HybridCache` clinic hours; reconnect fallback)
- **SignalR Surface (`/hubs/clinic-ops`):**
  - Strongly typed `ClinicOperationsHub : Hub<IClinicOperationsClient>` with `[Authorize]` (0 anonymous methods), dual **JSON + MessagePack (`11.0.1`)**, integer-keyed `[MessagePackObject]` DTOs with **zero PII**.
  - Groups: `admins` (Admins only) and `clinic:{clinicId}` (Employees only) -> zero duplicate sends and automatic coverage for newly created clinics.
  - Push methods: `BookingStateChanged`, `QueuePositionUpdated` (`Clients.User(patientUserId)`), `ClinicBoardUpdated`.
  - Streaming method: `IAsyncEnumerable<ClinicBoardSnapshotDto> StreamClinicBoard(int clinicId, DateOnly date, CancellationToken ct)` backed by bounded `Channel<ClinicBoardSnapshotDto>` (`DropOldest`).

## 3. Planned Changes

1. **Domain Evolution (`Domain` & `Common`):**
   - Add `BookingStatus` enum (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, `NoShow`).
   - Extend `Booking` with `Status`, `AppointmentEndUtc` (`DurationMinutes` 15 to 120, default 30), `CheckedInAtUtc`, `ConsultationStartedAtUtc`, `CompletedAtUtc`, and encapsulated transition methods (`CheckIn`, `StartConsultation`, `Complete`, `MarkNoShow`, updated `Cancel` allowing `Scheduled` only).
   - Add `BookingErrors.InvalidStatusTransition` and `BookingErrors.InvalidDuration`; extend `CsCheck` property tests to fuzz all state-machine transitions and slot intervals.

2. **Infrastructure & Partial GiST Migration (`Infrastructure`):**
   - Map `Status` as string, `AppointmentEndUtc`, lifecycle timestamps, and generated stored `"AppointmentPeriod"` (`tstzrange("AppointmentStartUtc", "AppointmentEndUtc", '[)')`).
   - Add migration `AddBookingLifecycleAndRangeExclusion` enabling `btree_gist` and replacing the point-in-time index with `EX_Bookings_ClinicId_AppointmentPeriod`.
   - Refine [BookingPlacement.cs](../../PatientBooking.Api.Application/Features/Bookings/Common/BookingPlacement.cs) (which already accepts the `Idempotency-Key` header) to distinguish PostgreSQL error codes accurately:
     - `23P01` (`ExclusionViolation` on `EX_Bookings_ClinicId_AppointmentPeriod`) -> immediate `BookingErrors.SlotUnavailable`, zero retries.
     - `23505` (`UniqueViolation`) on the `(PatientId, IdempotencyKey)` unique index -> replay and return the winning `GetBookingDto` instead of falsely returning `409 Conflict` on concurrent same-key retries.
     - `23505` (`UniqueViolation`) on the booking-number unique index -> re-allocate booking number inside the retry loop.
   - Enforce deterministic sorted `ORDER BY ... FOR UPDATE` row locking on any multi-row write path and use `Rune`-boundary truncation (`EnumerateRunes()`) wherever free-text fields are truncated to column widths.
   - Implement `GetClinicBoard` read query via `Dapper.AOT` + `NpgsqlBatch` (reusing Phase 9's `HybridCache` clinic operating hours).

3. **Application Slices & Realtime Ports (`Application`):**
   - Add vertical slices `CheckInBooking/`, `StartConsultation/`, `CompleteBooking/`, `MarkNoShow/`, `GetClinicBoard/` registered explicitly in `ApplicationModule.AddApplication()`.
   - Add `IClinicOperationsNotifier` and `IUserConnectionRevoker` ports under `Abstractions/Realtime/` (guarded by Phase 8's `ArchUnitNET` rules so `Application` stays 100% free of SignalR packages).
   - Project `Patient.UserId` inside the existing write query (zero extra DB round trip) and enqueue post-commit notifications into the bounded realtime dispatch channel.
   - Call `IUserConnectionRevoker.RevokeUserConnectionsAsync` post-commit in `DeleteEmployee`, `DeleteAccount`, `DeleteUser`, and `RevokeSession`.

4. **SignalR 11 Hub, MessagePack, Valkey Backplane & Security (`Api` + `ServiceDefaults`):**
   - Register `AddSignalR().AddMessagePackProtocol()` and conditionally wire `.AddStackExchangeRedis(valkeyConn, o => o.Configuration.ChannelPrefix = RedisChannel.Literal("PatientBooking.SignalR"))` when the Valkey connection string is configured (proving scale-out readiness without breaking single-node startup if disabled).
   - Add source-generated, integer-keyed `[MessagePackObject]` / `[Key(n)]` DTOs in `PatientBooking.Api/Realtime/Contracts/` (zero reflection, zero PII) and register HTTP DTOs in Phase 9's `ApiJsonSerializerContext`.
   - Map `/hubs/clinic-ops` with `CloseOnAuthenticationExpiration = true`, `EnableAuthenticationRefresh = true`, `OnAuthenticationRefresh` (subject match + active non-deleted DB user via compiled query), `OnAuthenticationRefreshedAsync()` (re-sync clinic group), and `AllowStatefulReconnects = true`.
   - Add `OnMessageReceived` in `Program.cs` reading `access_token` from query string only for `/hubs` paths; add dedicated `SignalRCors` policy (validated `Cors:AllowedOrigins` + `.AllowCredentials()`); partition `/hubs` inside `GlobalLimiter`.
   - **Verified `.NET 11.0.1` OTel wiring (`measured`) in `ServiceDefaultsExtensions.cs`:**
     - `WithTracing(t => ... .AddSource("Microsoft.AspNetCore.SignalR.Server"))`
     - `WithMetrics(m => ... .AddMeter("Microsoft.AspNetCore.Http.Connections"))`

5. **Tests, Benchmarks & Docs:**
   - Zero-Docker `BookingTests` + `CsCheck` state-machine fuzzing.
   - `BenchmarkDotNet` addition: compare MessagePack vs source-generated JSON byte size, ns/op, and allocated bytes for a 60-slot `ClinicBoardSnapshotDto`.
   - Integration tests (`Testcontainers.PostgreSql` + `Testcontainers.Redis` Valkey + `WebApplicationFactory` + `HubConnectionBuilder`):
     1. Overlap `[10:15, 10:45)` vs `[10:00, 10:30)` rejected `409` (`23P01`); adjacent `[10:30, 11:00)` succeeds; cancel frees slot; concurrent identical `Idempotency-Key` requests replay the winning booking via `23505`.
     2. Unauthenticated connection rejected (`401`).
     3. Both JSON and MessagePack clients connect and receive events; assert MessagePack payload is strictly smaller than JSON.
     4. Clinic-scoped isolation + `admins` group receives events for clinics created after admin connected + patient receives `QueuePositionUpdated` while other patients receive nothing.
     5. `.NET 11` in-place `WithAuthenticationRefresh(...)` keeps connection alive; unrefreshed expired token closes connection (`CloseOnAuthenticationExpiration`).
     6. Employee soft-delete / user delete immediately aborts active WebSocket via `UserConnectionRegistry`.
     7. Multi-instance Valkey backplane proof: two `WebApplicationFactory` API instances wired to the same Valkey container broadcast a booking write on Instance A to a SignalR MessagePack client connected to Instance B.
     8. Captured OTel `Activity` tags (`url.query = access_token=REDACTED`) and logs contain zero raw JWT.
     9. Rolled-back write sends zero messages; slow/failing hub never delays or fails HTTP write response.
   - Write `docs/realtime.md` and ADR `011` (`011-partial-gist-slots-and-signalr11-messagepack.md`); update `AGENTS.md` and `docs/deployment.md`.

## 4. Verification Gate (Phase 10)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `ArchUnitNET` proves Domain has 0 Npgsql refs and Application has 0 SignalR refs.
4. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
5. `dotnet test PatientBooking.App.slnx` -> all prior tests + GiST overlap, idempotency replay, SignalR 11 auth-refresh, MessagePack, Valkey two-instance backplane, and redaction tests pass.
6. `BenchmarkDotNet` records JSON vs MessagePack bytes/ns/allocations on `ClinicBoardSnapshotDto`.
7. Navigator: `get_endpoint_map` -> **50** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
8. `/openapi/v1.json` -> `3.2.0`, 50 operations, zero `/hubs` paths; stop `PatientBooking.Api.exe`.
9. Aspire local smoke (`aspire start --non-interactive --isolated`): SignalR connection + booking transition visible in Aspire Dashboard with `access_token=REDACTED`; `aspire stop` cleanly afterward; clean Linux `dotnet/sdk:11.0` container check passes 0/0; 0 discard arms; 0 vulnerable packages; skills parity; pure LF.

---

## Completed Implementation & Empirical Results (filled at Phase 10 close-out)
- *Pending Phase 10 execution.*
