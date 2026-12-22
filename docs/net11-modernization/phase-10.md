# Phase 10 - Clinic Operations Lifecycle, Partial GiST Slots & SignalR 11 + MessagePack (+ Valkey Backplane)

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons, [phase-10-tasks.md](phase-10-tasks.md) for the task-by-task execution plan, and [../decisions/012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md](../decisions/012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md) for the Phase 9 baselines this phase builds on.

## 1. Context & Settled Decisions

- **Verified starting point (`measured`, HEAD `4f02afd`, post-Phase 9 `4d574a0`):**
  - `357/357` tests green, 0 warnings/errors, OpenAPI `3.2.0` (`docs/openapi/v1.json`) with **45** explicitly authorized `minimal-api` operations (`0` unmarked, `/api/defaultauth` removed).
  - Both staging (`staging-api.industrialhinterlands.cloud`, `docker-compose.staging.yml`, auto-migrating) and production (`api.industrialhinterlands.cloud`, root `docker-compose.yml`, manual `--migrate`) run `4d574a0` with `valkey/valkey:9.2.2-alpine`, `VALKEY_PASSWORD`, and `TRUSTED_PROXY_CIDR=10.0.1.0/24`.
  - Phase 9 dropped `Dapper.AOT`, `EF.CompileAsyncQuery`, and `Verify.XunitV3` (ADR 012). Phase 10 therefore uses **raw `Npgsql`** (`IClinicBoardReadStore`, matching `ClinicReadStore`), **plain `AsNoTracking()` EF queries** in `OnAuthenticationRefresh`, and plain xUnit (`GoldenFile.cs` where snapshots help). `RecyclableMemoryStreamManager` (`4.0.1`) is already registered singleton in `CachingModule.cs`.
  - Phase 10's ADR number is **`013`** (`docs/decisions/013-partial-gist-slots-and-signalr11-messagepack.md`).
  - Zero production free-text truncation sites exist (`Substring`/`Truncat` = 0 hits) and Phase 10 adds no free-text column, so `Rune`-boundary truncation is not applicable here.

- **Empirically verified PostgreSQL 18 range-overlap design (`measured` on `postgres:18.7-alpine`):**
  - PG 18 `UNIQUE (clinic_id, period WITHOUT OVERLAPS) WHERE (deleted_at_utc IS NULL)` fails with `42601`, and `GENERATED ALWAYS AS (tstzrange(start, start + make_interval(mins => duration), '[)')) STORED` fails with `42P17` (`timestamptz + interval` is `STABLE`).
  - `btree_gist` (`1.2` to `1.8`) has `trusted = t` on `postgres:18.7-alpine`. Empirically verified as a non-superuser DB owner (`NOSUPERUSER NOCREATEDB NOCREATEROLE`): `CREATE EXTENSION IF NOT EXISTS btree_gist;`, generated stored `tstzrange`, and partial `EXCLUDE USING gist` all succeed, and overlapping inserts fail with **`23P01` (`exclusion_violation`)**.
  - **Verified schema design:** Store `AppointmentStartUtc` and `AppointmentEndUtc` (UTC `DateTimeOffset` in Domain, zero `NpgsqlTypes` in Domain), add check constraint `"AppointmentEndUtc" > "AppointmentStartUtc"`, generate:
    `"AppointmentPeriod" tstzrange GENERATED ALWAYS AS (tstzrange("AppointmentStartUtc", "AppointmentEndUtc", '[)')) STORED`
    and add partial GiST exclusion:
    `CONSTRAINT "EX_Bookings_ClinicId_AppointmentPeriod" EXCLUDE USING gist ("ClinicId" WITH =, "AppointmentPeriod" WITH &&) WHERE ("DeletedAtUtc" IS NULL AND "Status" <> 'NoShow')`.
  - Add shadow `uint xmin` (`IsRowVersion()`) on `Booking` so concurrent lifecycle transitions (`CheckIn` vs `Cancel`, `StartConsultation` vs `NoShow`) surface as `409 database.concurrency-conflict` via `GlobalExceptionHandler`.
  - **Live DB migration safety (`AddBookingLifecycleAndRangeExclusion`):** Use `SET LOCAL lock_timeout = '10s';` before the table-rewriting stored generated column DDL. Backfill `"Status"` as `'Cancelled'` where `"DeletedAtUtc" IS NOT NULL` and `'Scheduled'` where `"DeletedAtUtc" IS NULL`, backfill `"AppointmentEndUtc" = "AppointmentStartUtc" + interval '30 minutes'`, run a fail-loud `DO $$ ... RAISE EXCEPTION` overlap check before adding `EX_Bookings_ClinicId_AppointmentPeriod` (never silently delete or mutate live rows), drop `IX_Bookings_ClinicId_AppointmentStartUtc`, and add a filtered clinic-board index on `("ClinicId", "AppointmentDateUtc") WHERE ("DeletedAtUtc" IS NULL)`.

- **Locked slot, lifecycle, and OpenAPI contract decisions (JP-approved):**
  - **Slot alignment & duration:** Allow **15-minute start boundaries** (`:00`, `:15`, `:30`, `:45` with 0s/0ms), optional nullable `DurationMinutes` (`int?`, default `30`, 15-minute increments in `[15, 120]`) on both `CreateBookingDto` and `CreateBookingForPatientDto`, and enforce that the full `[Start, End)` interval stays on the same UTC date and satisfies `End <= CloseTime`.
  - **State machine:** `BookingStatus` enum in `PatientBooking.Api.Common` (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, `NoShow`):
    - `Scheduled -> CheckedIn -> InConsultation -> Completed`
    - `Scheduled -> Cancelled` (sets `DeletedAtUtc = now`, preserves 6-hour notice rule, frees GiST slot)
    - `Scheduled -> NoShow` (requires `now >= AppointmentStartUtc`, keeps `DeletedAtUtc = null` so the board retains history, frees GiST slot via `"Status" <> 'NoShow'`)
  - **Transition responses & `GetBookingDto` compatibility:** The 4 staff transition endpoints return `200 OK` with a focused zero-PII `BookingLifecycleDto`. `GetBookingDto` keeps its 9 existing positional parameters untouched and adds non-`required` optional properties (`AppointmentEndUtc`, `Status`) populated centrally in `BookingProjections.ProjectToGetBookingDto()`, preserving **0** unapproved `scripts/check_openapi.py` breaking changes.
  - **Queue position rule:** 1-based rank among `CheckedIn` bookings for `(clinicId, date)` ordered by `(CheckedInAtUtc, Id)`, recomputed and pushed via `QueuePositionUpdated` to affected waiting patients whenever a booking checks in, starts consultation, cancels, or is marked no-show.
  - **Phase 9 small carryovers folded into Phase 10:** Add `[MaxLength(PasswordPolicy.MaximumUtf16Length)]` to `ResetPasswordDto.NewPassword`, and fix the `"unreacehable"` typo and noisy non-messaging stack-trace log in `RabbitMqConnectionProvider` / `RabbitMqConnectionProviderLoggerExtensions`.

- **Native `.NET 11.0.1` SignalR, security & backplane design (hardened by Parallel Dual Panel):**
  - Verified on `Microsoft.AspNetCore.App 11.0.1` (`measured`): `HttpConnectionDispatcherOptions` exposes `CloseOnAuthenticationExpiration`, `EnableAuthenticationRefresh`, `MaximumAuthenticationExpiration`, `AllowStatefulReconnects`, and `Func<AuthenticationRefreshContext, Task<bool>> OnAuthenticationRefresh`; `Hub` exposes `virtual Task OnAuthenticationRefreshedAsync()`.
  - Verified on `MessagePack 2.5.307` (`lib/net6.0`, `measured`): includes `DateOnly` and `TimeOnly` formatters; still enforce explicit round-trip serialization tests on every SignalR contract.
  - **Custom `SubUserIdProvider : IUserIdProvider`:** Required because `Program.cs` sets `MapInboundClaims = false`, so the user ID claim is `"sub"` (`JwtRegisteredClaimNames.Sub`), not `ClaimTypes.NameIdentifier`.
  - **Explicit CORS split:** Switch `app.UseCors(ApiModule.CorsPolicyName)` to parameterless `app.UseCors()`, attach `.RequireCors(ApiModule.CorsPolicyName)` on `MapApi()`, and attach `.RequireCors(ApiModule.SignalRCorsPolicyName)` on `MapHub(...)` (using the same validated `Cors:AllowedOrigins` with `.AllowCredentials()`, failing closed when origins are empty). Implicit `UseRouting()` ensures endpoint CORS metadata is active before `UseRateLimiter()` returns 429s.
  - **JWT expiry & lockout parity:** In `JwtBearerEvents.OnTokenValidated`, verify both `u.DeletedAtUtc == null` AND `(u.LockoutEnd == null || u.LockoutEnd <= now)` (matching `OnAuthenticationRefresh`), and guard `context.Properties.ExpiresUtc ??= ...` from `SecurityToken.ValidTo` alongside `MaximumAuthenticationExpiration` so `CloseOnAuthenticationExpiration = true` can never silently no-op.
  - **Cross-clinic IDOR prevention:** All 5 staff endpoints require `AuthorizationPolicies.AdminOrEmployee` AND every transition handler explicitly filters `b.Id == bookingId && b.ClinicId == clinicId` (returning `404 bookings.not-found` on mismatch).
  - **Stream re-authorization & connection caps:** Track active connections and per-connection `StreamClinicBoard` subscriptions (`CancellationTokenSource` + `clinicId`) in `UserConnectionRegistry`. Register in `OnConnectedAsync` before DB queries (cleanup via `Context.ConnectionAborted` + `OnDisconnectedAsync`), enforce per-user connection cap (5) and per-connection active stream cap (3), cancel unauthorized streams in `OnAuthenticationRefreshedAsync()` when roles/clinics change, and revoke connections post-commit in `DeleteEmployee`, `UpdateEmployee` (when `ClinicId` changes), `DeleteAccount`, `DeleteUser`, and `RevokeSession` (local + Valkey pub/sub `PatientBooking.SignalR.RevokeUser` when Valkey is configured).
  - **Multi-instance `StreamClinicBoard` & write isolation:** Because `RedisHubLifetimeManager` only relays `IHubContext` sends and not server-side `IAsyncEnumerable` channels, use a lightweight `ClinicBoardInvalidationBus` (in-process registry + Valkey pub/sub `PatientBooking.SignalR.BoardDirty` when Valkey is configured, local-only fallback when unset). `StreamClinicBoard` subscribes BEFORE fetching the initial snapshot and coalesces bursts through a 1-slot bounded `Channel<bool>` (`Capacity = 1, DropOldest`). Post-commit hub broadcasts flow through a bounded `Channel<RealtimeDispatchItem>` (`Capacity = 1024, DropOldest`) drained by a `BackgroundService` that isolates dispatch/backplane exceptions so Valkey outages never stall or fail HTTP writes.
  - **Zero custom OTel `url.query` redaction processor:** Native `.NET 11.0.1` already emits `access_token=REDACTED`; enforce with an OTel `Activity` + Serilog capture test.
  - **Local Windows TLS proxy caveat:** Local Windows AV/proxy TLS interception currently breaks local `aspire start` (`502`) and local `docker build` (`NU1301 PartialChain`), while `dotnet build`, `dotnet format`, `scripts/check_openapi.py`, Testcontainers `dotnet test`, and GitHub Actions CI (`ubuntu-latest`) run cleanly. Use CI (`build` + `deploy-staging`) + live staging smoke when local Aspire or Docker build hits the proxy.

## 2. Target Metrics

- **Packages (verified from `api.nuget.org` & `obj/project.assets.json` on 2026-12-21):**
  - `Microsoft.AspNetCore.SignalR.Protocols.MessagePack` `11.0.1` (`Api`, `Tests`, `Benchmarks`)
  - `Microsoft.AspNetCore.SignalR.StackExchangeRedis` `11.0.1` (`Api`)
  - `Microsoft.AspNetCore.SignalR.Client` `11.0.1` (`Tests`)
  - `MessagePack` `2.5.307` and `MessagePack.Annotations` `2.5.307` (central pin in `Directory.Packages.props` under `CentralPackageTransitivePinningEnabled=true`, matching `11.0.1`'s `>= 2.5.303` constraint; `StackExchange.Redis 2.13.17` is already resolved via `Aspire.StackExchange.Redis.DistributedCaching 17.0.2`)
- **REST Surface:** 45 existing routes stay backward-compatible + **5** new explicitly authorized staff routes (`AdminOrEmployee`) -> **50** total (`0` unmarked, `0` unapproved breaking changes in `scripts/check_openapi.py`):
  - `POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/check-in`
  - `POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/start`
  - `POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/complete`
  - `POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/no-show`
  - `GET /api/clinic/{clinicId:int}/board?date=yyyy-MM-dd` (non-PII operational slot grid + queue positions via raw `Npgsql` + `HybridCache` clinic hours; reconnect fallback)
- **SignalR Surface (`/hubs/clinic-ops`):**
  - Strongly typed `ClinicOperationsHub : Hub<IClinicOperationsClient>` with `[Authorize]` (`0` anonymous methods; Patients connect for `QueuePositionUpdated`, Admins/Employees also receive clinic events and stream boards), dual **JSON + MessagePack (`11.0.1`)**, integer-keyed `[MessagePackObject]` / `[Key(n)]` contracts with **zero PII**.
  - Groups: `admins` (Admins only) and `clinic:{clinicId}` (active Employees for that clinic only) -> zero duplicate sends and automatic coverage for newly created clinics.
  - Push methods: `BookingStateChanged`, `QueuePositionUpdated` (`Clients.User(patientUserId)` via `SubUserIdProvider`), `ClinicBoardUpdated`.
  - Streaming method: `IAsyncEnumerable<ClinicBoardSnapshotDto> StreamClinicBoard(int clinicId, DateOnly date, CancellationToken ct)` with explicit clinic authorization, per-connection cap, subscribe-before-snapshot, 1-slot coalescing, and cross-instance `BoardDirty` pub/sub.

## 3. Planned Changes

1. **Small Phase 9 Carryovers (`Application`, `Infrastructure`):**
   - Add `[MaxLength(PasswordPolicy.MaximumUtf16Length)]` to `ResetPasswordDto.NewPassword`.
   - Fix `"unreacehable"` typo in `RabbitMqConnectionProviderLoggerExtensions.cs` and reduce noisy non-messaging exception stack-trace logs when RabbitMQ is absent.

2. **Domain Evolution (`Common`, `Domain`):**
   - Add `BookingStatus` enum in `PatientBooking.Api.Common` (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, `NoShow`).
   - Extend `Booking` with `Status`, `AppointmentEndUtc` (`DefaultDurationMinutes = 30`, `MinDurationMinutes = 15`, `MaxDurationMinutes = 120`, `DurationStepMinutes = 15`), `CheckedInAtUtc`, `ConsultationStartedAtUtc`, `CompletedAtUtc`, `ValidateDuration(int)`, and encapsulated transition methods (`CheckIn`, `StartConsultation`, `Complete`, `MarkNoShow`, updated `Cancel`).
   - Add `BookingErrors.InvalidStatusTransition` (`ConflictError`, `bookings.invalid-status-transition`) and `BookingErrors.InvalidDuration` (`BadRequestError`, `bookings.invalid-duration`).
   - Extend `BookingTests` and `DomainPropertyTests` (`CsCheck`) to fuzz every transition pair, duration boundary, and slot interval.

3. **Infrastructure, Partial GiST Migration & OID-Safe Persistence Classification (`Infrastructure`, `Application`):**
   - Update `BookingConfiguration` (`Status` string max 32, `AppointmentEndUtc`, lifecycle timestamps, shadow `uint xmin`, check constraint `CK_Bookings_AppointmentEndAfterStart`, generated stored `AppointmentPeriod` `tstzrange`, drop `IX_Bookings_ClinicId_AppointmentStartUtc`, add filtered board index).
   - Add `AddBookingLifecycleAndRangeExclusion` migration enabling `btree_gist`, setting `lock_timeout = '10s'`, backfilling `Status` and `AppointmentEndUtc`, verifying zero pre-existing overlaps via fail-loud `RAISE EXCEPTION`, and creating `EX_Bookings_ClinicId_AppointmentPeriod` (`WHERE ("DeletedAtUtc" IS NULL AND "Status" <> 'NoShow')`).
   - Add `IPersistenceErrorClassifier` port in `Application/Abstractions/Persistence/` implemented in `Infrastructure` (`PostgresErrorClassifier`) mapping `23P01` (`EX_Bookings_ClinicId_AppointmentPeriod`), `23505` (`IX_Bookings_PatientId_IdempotencyKey`), `23505` (`IX_Bookings_ClinicId_AppointmentDateUtc_BookingNumber`), and `23505` (`IX_Bookings_PatientId_ClinicId`).
   - Update `BookingPlacement.cs`: optional `durationMinutes` (default `30`), full `[Start, End)` operating-hours end validation on same UTC day, and **OID-safe conflict handling** (on ANY recognized placement conflict, dispose/rollback tx, clear `ChangeTracker`, and check `FindByIdempotencyKeyAsync` FIRST before returning `SlotUnavailable` on `23P01` or retrying `BookingNumber`/`FirstTimeBooking` `23505`; rethrow unrecognized `DbUpdateException`).
   - Update `CreateBookingDto`, `CreateBookingForPatientDto`, and both validators for 15-minute starts (`:00`, `:15`, `:30`, `:45`) and optional `DurationMinutes` (15 to 120 in 15-minute steps).
   - Implement `IClinicBoardReadStore` / `ClinicBoardReadStore` in `Infrastructure` via raw `Npgsql` (quoted PascalCase SQL passing `StaticSqlScanner`, zero PII columns).

4. **Application Slices, Realtime Ports & Minimal API Endpoints (`Application`, `Api`):**
   - Add vertical slices `CheckInBooking/`, `StartConsultation/`, `CompleteBooking/`, `MarkNoShow/`, `GetClinicBoard/` registered explicitly in `ApplicationModule.AddApplication()`.
   - Add `BookingLifecycleDto` (zero PII) and add non-`required` optional `AppointmentEndUtc` and `Status` properties to `GetBookingDto`, populated centrally in `BookingProjections.ProjectToGetBookingDto()`.
   - Add `IClinicOperationsNotifier` and `IUserConnectionRevoker` ports under `Abstractions/Realtime/` (verified zero SignalR refs in `Application` by `ArchUnitNET`).
   - Project `Patient.UserId` in booking mutation queries (zero extra round trip) and enqueue post-commit realtime notifications (plus recomputed queue positions for waiting `CheckedIn` bookings of that clinic/date).
   - Call `IUserConnectionRevoker.RevokeUserConnectionsAsync(userId, ct)` post-commit in `DeleteEmployee`, `UpdateEmployee` (when `ClinicId` changes), `DeleteAccount`, `DeleteUser`, and `RevokeSession`.
   - Add the 5 `IEndpoint` classes under `PatientBooking.Api/Features/Bookings/` (`AdminOrEmployee`, complete XML/OpenAPI descriptions) and register all new HTTP DTOs in `ApiJsonSerializerContext`.

5. **SignalR 11 Hub, MessagePack, Valkey Backplane, Security & OTel (`Api`, `ServiceDefaults`):**
   - Register `AddSignalR().AddMessagePackProtocol()` and conditional fail-open `.AddStackExchangeRedis(...)` (`AbortOnConnectFail = false`, 500ms connect/sync/async timeouts, `BacklogPolicy.FailFast`, `ChannelPrefix = RedisChannel.Literal("PatientBooking.SignalR")`, skipped on `isBuildTimeOpenApi || migrateOnly` or blank `ConnectionStrings:cache`).
   - Register `SubUserIdProvider`, `UserConnectionRegistry` (with optional Valkey `PatientBooking.SignalR.RevokeUser` pub/sub), `ClinicBoardInvalidationBus` (with optional Valkey `PatientBooking.SignalR.BoardDirty` pub/sub), and bounded `Channel<RealtimeDispatchItem>` + `RealtimeDispatchService` (`BackgroundService`).
   - Update `Program.cs` & `ApiModule.cs`: `app.UseCors()` + `.RequireCors(ApiModule.CorsPolicyName)` on `MapApi()` + `.RequireCors(ApiModule.SignalRCorsPolicyName)` on `MapHub`; `OnMessageReceived` for `/hubs/clinic-ops`; `OnTokenValidated` checking `DeletedAtUtc == null` + non-locked-out + setting `ExpiresUtc`; `GlobalLimiter` partitioning `/hubs` (`hub:<ip>`, 30/1m, `QueueLimit = 0`) separately from REST (`api:<ip>`).
   - Map `/hubs/clinic-ops` with `CloseOnAuthenticationExpiration = true`, `EnableAuthenticationRefresh = true`, `MaximumAuthenticationExpiration`, `AllowStatefulReconnects = true`, and `OnAuthenticationRefresh` (verifying `PreviousUser.sub == NewUser.sub` + active non-deleted non-locked-out user via plain `AsNoTracking()` EF query + active refresh-token check when applicable).
   - Implement `ClinicOperationsHub` (`[Authorize]`, `OnConnectedAsync`, `OnDisconnectedAsync`, `OnAuthenticationRefreshedAsync`, `StreamClinicBoard`) and zero-PII `[MessagePackObject]` / `[Key(n)]` contracts under `PatientBooking.Api/Realtime/Contracts/`.
   - Wire SignalR OTel in `ServiceDefaultsExtensions.cs`: `.AddSource("Microsoft.AspNetCore.SignalR.Server")` and `.AddMeter("Microsoft.AspNetCore.Http.Connections")`.

6. **Tests, Benchmarks & Documentation (`Tests`, `Benchmarks`, `docs/`):**
   - Zero-Docker `BookingTests`, `DomainPropertyTests`, MessagePack contract round-trip tests, and `ArchitectureTests` (proving Domain has 0 Npgsql/EF/AspNetCore refs, Application has 0 SignalR refs, and `StaticSqlScanner` passes all raw SQL).
   - `BookingLifecycleAndGistTests` (Testcontainers PostgreSQL): `[10:15, 10:45)` overlap `409` (`23P01`), adjacent `[10:30, 11:00)` `200`, cancel + no-show slot release, concurrent identical `Idempotency-Key` replay under `23P01`/OID race, cross-clinic IDOR `404`, concurrent `xmin` transition `409`, `GetClinicBoard` ordering and zero PII.
   - `SignalRClinicOpsTests` (Testcontainers PostgreSQL + Valkey + dual `WebApplicationFactory` + `HubConnectionBuilder`): `401` unauth, JSON + MessagePack connect/receive + strict byte-size assertion, CORS preflight + 429 CORS headers, clinic-scoped isolation + `admins` new-clinic coverage + patient `QueuePositionUpdated`, `.NET 11` `WithAuthenticationRefresh` keep-alive + expired token disconnect, `DeleteEmployee`/`DeleteUser`/`RevokeSession`/`UpdateEmployee` instant abort + active stream cancellation, two-instance Valkey backplane broadcast & cross-instance `StreamClinicBoard` dirty sync, OTel `access_token=REDACTED` + Serilog zero-JWT capture, rollback zero-send + slow/failing hub write isolation.
   - `BenchmarkDotNet` (`MessagePackVsJsonBenchmarks`): 60-slot `ClinicBoardSnapshotDto` MessagePack vs source-generated JSON byte size, ns/op, and allocated bytes.
   - Write `docs/realtime.md` and `docs/decisions/013-partial-gist-slots-and-signalr11-messagepack.md`; update `docs/deployment.md`, `phase-10.md`, and `net11-modernization-handoff.md`; prepare the protected `AGENTS.md` close-out patch for JP.

## 4. Verification Gate (Phase 10)

1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors** (also exports `docs/openapi/v1.json`).
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json` -> exit `0`, OpenAPI `3.2.0`, **50** operations, zero `/hubs` paths, zero unapproved breaking changes.
4. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
5. `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` -> 0 vulnerable packages.
6. `dotnet test PatientBooking.App.slnx` -> all 357 prior tests + zero-Docker domain/ArchUnit/MessagePack tests + GiST/lifecycle/idempotency tests + SignalR 11/MessagePack/Valkey two-instance/redaction tests green.
7. `BenchmarkDotNet` (`PatientBooking.Benchmarks`, `--job short --filter "*MessagePack*"`) records JSON vs MessagePack bytes/ns/allocations on 60-slot `ClinicBoardSnapshotDto`.
8. Navigator (`cwm-roslyn-navigator` after `Reloading: false`): `get_endpoint_map` -> **50** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
9. Clean CI + Staging verification: push to `master` -> GitHub Actions `build` + `deploy-staging` green (Linux `dotnet/sdk:11.0`, Docker image publish, automatic staging migration applying `AddBookingLifecycleAndRangeExclusion`, live staging `/health/ready` + `/openapi/v1.json` 50 ops). Local Aspire smoke (`aspire start --non-interactive --isolated`) if local TLS proxy allows, otherwise document CI + staging smoke as the verified fallback.
10. Zero discard arms over `AppError`/`Outcome`, `.claude/skills/` == `.agents/skills/`, pure LF everywhere, `PatientBooking.Api.exe` stopped, and JP approval gate reached before protected `AGENTS.md` update + production deploy + manual production `--migrate`.

---

## Completed Implementation & Empirical Results (filled at Phase 10 close-out)
**Shipped:** booking lifecycle and durations, the partial GiST exclusion
(`AddBookingLifecycleAndRangeExclusion`), 5 staff routes, and `/hubs/clinic-ops` with JSON and MessagePack.
Design: [ADR 013](../decisions/013-partial-gist-slots-and-signalr11-messagepack.md). Client contract:
[realtime.md](../realtime.md). Deploy runbook:
[deployment.md](../deployment.md#phase-10-realtime-hub-and-booking-lifecycle-migration).

**Results (`measured` unless marked):**

| Check | Result |
|---|---|
| Release build | 0 warnings, 0 errors |
| Vulnerable packages | 0 |
| OpenAPI | 3.2.0, 50 operations, 39 schemas, 0 unapproved breaking changes |
| `BookingLifecycleAndGistTests` | 50/50 |
| `SignalRClinicOps*` tests | 38/38 |
| `ArchitectureTests` | 45/45 |
| Full suite | 465/465, 0 failed, 0 skipped, 10m 47s |
| Commit | `2b5aa6d` |
| CI run | `51003724644`: `build` and, on attempt 3, `deploy-staging` and `deploy-production` passed. Attempts 1 and 2 failed in `deploy-staging` with `request failed (TimeoutError)` |
| Image | `ghcr.io/gramnaster/patientbooking-api@sha256:e95a8411739f4804c36e93d9a82e5a3edc49b7b2a90d0eaffdd838d32c37acd2` |
| Staging smoke | `/health/ready` 200, unauthenticated hub negotiate 401, OpenAPI 3.2.0 with 50 operations |
| Production pre-checks | `pg_dump` readable by `pg_restore --list` (no test restore), key ring archived, overlap query 0 rows |
| Production deploy | 2026-12-22 08:28 UTC, CI smoke passed; previous image `sha256:b0b0916fda43fb4519b6d50c9ce3349b272040eddc8ca9db7390e056dcfd636b` |
| Production migration | Manual `--migrate` at 08:29 UTC, exit 0; `EX_Bookings_ClinicId_AppointmentPeriod` and `20261222010724_AddBookingLifecycleAndRangeExclusion` present |
| Production smoke | `/health/live`, `/health/ready` (database Healthy), `/api/clinic` 200; unauthenticated hub negotiate 401; OpenAPI 3.2.0, 50 operations, same set as the repo spec |
| 60-slot board payload | JSON 17390 bytes, MessagePack 2942 bytes (timings in ADR 013) |

Authenticated booking and hub flows were not exercised against production.

**Where the code differs from the plan above:**

- The hub relays through its own Valkey pub/sub channel, not `AddStackExchangeRedis` (ADR 013).
- `OnAuthenticationRefresh` checks the `sub` claim and an active account, not the refresh token.
- Queue positions are pushed after check-in and start only. Cancel and no-show apply to `Scheduled`
  bookings, so they cannot move the queue.

**Known gaps:**

- Password reset, two-factor changes, and refresh token reuse detection do not close hub connections.
- Tests prove that revocation closes connections for every revoking action. They do not prove
  connection-registry release for account, user, and employee deletion or update, or board-bus
  unsubscribe on revocation, because those types are internal.
- The root `docker-compose.yml` does not map `Cors__AllowedOrigins__0`.
