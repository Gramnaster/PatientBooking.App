# Phase 10 Execution Plan: Clinic Operations Lifecycle, Partial GiST Slots & SignalR 11 + MessagePack (+ Valkey Backplane)

Companion to [phase-10.md](phase-10.md), [../net11-modernization-handoff.md](../net11-modernization-handoff.md), and [../decisions/012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md](../decisions/012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md).
Priority order: **Correctness > Security > Performance > Simplicity** (`.claude/rules/priorities.md`).

Execution mode: task-by-task under `~/.claude/skills/subagent-model-tiers/SKILL.md`:
- **Main session (thin coordinator):** Claude Code **Opus 5.6 (`medium`)** or **Sonnet 5.6 (`medium`)**. Do NOT configure or reference deprecated `/advisor` / `advisorModel`, and NEVER use `max` effort.
- **Haiku 5.5 (`model: "haiku"`, `effort: "low"`):** all bounded lookups (`<100k`, `spannercg_explore` + Roslyn first), all synchronous single-shell build/format/OpenAPI/test gates (redirecting verbose output to a scratch file, extracting exact summary lines, NEVER spawning `Monitor` watchers), and `gh run watch` / `gh run view`.
- **Sonnet 5.6 (`model: "sonnet"`, `effort: "low"` / `"medium"` / `"high"`):** scoped production slices, separate integration test-harness slices (`<100k` context, 0 internal compactions), and routine quality reviews (`medium`). Every coder uses `Edit`/`Write` tools exclusively (NEVER inline Python, heredocs, `sed -i`, or PowerShell `Set-Content`/`Out-File` on repo files, which trigger `pre_tool_guard.py`) and batches all edits in its slice before running the first build.
- **High-stakes checkpoints (Parallel Dual `xhigh` Panel):** Run **GPT-6.3 Astra (`xhigh`)** via `codex exec` and **Gemini Neon (`xhigh`)** via `agy --model gemini-4-neon-xhigh --mode plan --sandbox --settings "C:\Users\jocvi\.gemini\antigravity-cli\readonly-review.settings.json" --add-dir "$TMP_WIN" --print-timeout 900s` concurrently (`run_in_background: true`, wait reactively, NEVER poll with `sleep`/`Start-Sleep`) against ONE shared temp brief written via `Write` tool outside the repo (never inline shell heredocs containing test filenames). Announce each panel with `[cross-agent N-M/18]` (session cap 18). Run a single post-fix Haiku re-check **once after review fixes land**.

**Pre-session setup (Lesson 60):** Disable unused MCP servers (browser, Figma, Cloudflare) before starting Claude Code so Haiku stays well below its `100k` 5x price cliff.

## Settled Decisions (JP-Locked & Parallel Dual Panel Hardened)

| # | Decision | Resolution |
|---|---|---|
| D1 | Baseline & Phase 9 carryovers | Start from `master` (`4f02afd`+, 357/357 tests, 45 routes / 0 unmarked, ADR `012` latest). Phase 10 ADR is **`013`**. Use raw `Npgsql` (`IClinicBoardReadStore`) instead of `Dapper.AOT`, plain `AsNoTracking()` EF queries instead of `EF.CompileAsyncQuery`, and plain xUnit `GoldenFile.cs` instead of `Verify.XunitV3`. Fold in `ResetPasswordDto.NewPassword` `[MaxLength(PasswordPolicy.MaximumUtf16Length)]` and `RabbitMqConnectionProvider` `"unreacehable"` typo / quiet non-messaging log fix. |
| D2 | Slot granularity & operating-hours end check | Allow 15-minute start boundaries (`:00`, `:15`, `:30`, `:45` with 0s/0ms), optional nullable `DurationMinutes` (`int?`, default `30`, 15-minute increments in `[15, 120]`) on `CreateBookingDto` and `CreateBookingForPatientDto`, and require full `[Start, End)` on the same UTC date with `End <= CloseTime`. |
| D3 | Lifecycle state machine, `NoShow` & API contracts | `BookingStatus` enum in `PatientBooking.Api.Common` (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, `NoShow`). `Cancel` allows `Scheduled` only, sets `DeletedAtUtc = now`, preserves 6h notice. `NoShow` allows `Scheduled` only when `now >= AppointmentStartUtc`, keeps `DeletedAtUtc = null`, and frees the GiST slot (`"Status" <> 'NoShow'`). Staff transitions return `200 OK` with zero-PII `BookingLifecycleDto`. `GetBookingDto` keeps 9 positional params and adds non-`required` optional `AppointmentEndUtc` + `Status` populated centrally in `BookingProjections.ProjectToGetBookingDto()` (0 unapproved `check_openapi.py` breaks). |
| D4 | Partial GiST migration, `xmin` & OID-safe idempotency | Verified on `postgres:18.7-alpine`: `btree_gist` is `trusted = t` and runnable by non-superuser DB owners. Migration `AddBookingLifecycleAndRangeExclusion` sets `SET LOCAL lock_timeout = '10s'`, creates `btree_gist`, adds columns, backfills `Status` (`'Cancelled'` if soft-deleted else `'Scheduled'`) and `AppointmentEndUtc` (`+ 30m`), checks for overlaps with fail-loud `RAISE EXCEPTION`, drops `IX_Bookings_ClinicId_AppointmentStartUtc`, adds check `CK_Bookings_AppointmentEndAfterStart`, generated stored `AppointmentPeriod` (`tstzrange`), `EX_Bookings_ClinicId_AppointmentPeriod`, and filtered board index. Add shadow `uint xmin` on `Booking`. In `BookingPlacement`, on ANY recognized placement conflict (`23P01` or `23505`), rollback tx, clear tracker, and check `FindByIdempotencyKeyAsync` FIRST (handles PG OID-order races where `23P01` or `BookingNumber` fires before `IX_Bookings_PatientId_IdempotencyKey`). |
| D5 | SignalR 11 security, CORS, `SubUserIdProvider` & revocation | `MapHub<ClinicOperationsHub>("/hubs/clinic-ops")` with `[Authorize]` (`SubUserIdProvider` reading `"sub"`), dual JSON + MessagePack (`11.0.1`, `MessagePack 2.5.307` pinned), `CloseOnAuthenticationExpiration = true`, `EnableAuthenticationRefresh = true`, `MaximumAuthenticationExpiration`, `AllowStatefulReconnects = true`. `OnTokenValidated` checks `DeletedAtUtc == null` AND non-locked-out AND sets `ExpiresUtc`. Switch `UseCors(ApiCors)` to `app.UseCors()` + `.RequireCors(ApiCors)` on `MapApi()` + `.RequireCors(SignalRCors)` on `MapHub` (fail-closed when `Cors:AllowedOrigins` is empty). `OnMessageReceived` reads `access_token` query ONLY for `/hubs/clinic-ops`. `GlobalLimiter` partitions `/hubs` (`hub:<ip>`, 30/1m, `QueueLimit = 0`). Enforce per-user connection cap (5) and per-connection stream cap (3), cancel unauthorized streams in `OnAuthenticationRefreshedAsync()`, and abort connections (local + Valkey `RevokeUser` pub/sub) on `DeleteEmployee`, `UpdateEmployee` (clinic change), `DeleteAccount`, `DeleteUser`, and `RevokeSession`. |
| D6 | Multi-instance backplane, `StreamClinicBoard` & write isolation | Conditional fail-open `AddStackExchangeRedis` (`AbortOnConnectFail = false`, 500ms timeouts, `BacklogPolicy.FailFast`, `ChannelPrefix = RedisChannel.Literal("PatientBooking.SignalR")`, skipped when `isBuildTimeOpenApi || migrateOnly` or blank `ConnectionStrings:cache`). Bounded `Channel<RealtimeDispatchItem>` (`1024`, `DropOldest`) + `BackgroundService` isolates HTTP writes from backplane/hub stalls. `ClinicBoardInvalidationBus` (local + Valkey `BoardDirty` pub/sub) + subscribe-before-snapshot + per-subscriber 1-slot coalescing channel keeps `StreamClinicBoard` race-free across instances. Every staff transition query filters BOTH `b.Id == bookingId && b.ClinicId == clinicId` (zero cross-clinic IDOR). |

## Global Invariants (Every Task)

- **Git & Deploy policy (`AGENTS.md`):** Stay directly on `master` (no feature branches). Once all verification checks pass, Claude Code may stage scoped paths (NEVER `.claude/settings.local.json` or `.codex/config.toml`), commit, run normal `git push origin master`, and watch CI (`build` + `deploy-staging`). NEVER use destructive flags (`--force`, `--no-verify`, `reset --hard`, `clean -f`). STOP for JP on protected governance/CI edits (`AGENTS.md`, `.github/workflows/**`, hooks), production deploy approval + manual production `--migrate`, ambiguous decisions, or 3 failed tries.
- **Line endings & edits:** Pure LF everywhere (Lesson 20). Always use `Edit`/`Write` tools on repo files. Format new C# files tripping `CURB0001` with `dotnet "$env:USERPROFILE\.nuget\packages\curb\0.7.2\tools\net10.0\curb.dll" format <file>` (Lesson 49).
- **Compiler & contract bar:** `0 warnings / 0 errors` under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, `runtime-async=on`; `dotnet format --verify-no-changes` exit `0`; `scripts/check_openapi.py` exit `0` (`0` unapproved breaking changes); `0` discard arms over `AppError`/`Outcome`; `0` vulnerable packages.
- **Windows CLI & local proxy caveat:** Set `$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'` and `$env:ASPIRE_CLI_TELEMETRY_OPTOUT='1'`. Stop `PatientBooking.Api.exe` after any local run. Local Windows TLS proxy interception currently breaks local `aspire start` (`502`) and local `docker build` (`NU1301 PartialChain`), while `dotnet build`, `dotnet format`, `scripts/check_openapi.py`, Testcontainers `dotnet test`, and GitHub Actions CI (`ubuntu-latest`) work cleanly; use CI + staging smoke when local Aspire/Docker-build hits the proxy.
- **Diagnostics authority:** `cwm-roslyn-navigator 0.15.0` cannot parse C# 15 `union`/`closed` (Lesson 22), so `dotnet build` is the diagnostics authority. Wait for `get_workspace_status` (`Reloading: false`) after any `.csproj` or `Directory.Packages.props` change before calling `get_endpoint_map` / `detect_antipatterns`.
- **Context & cache discipline:** Reuse a warm Sonnet coder via `SendMessage` ONLY if `<4.5 min` elapsed and context `<130k`; after a slow `xhigh` cross-agent panel (`>5 min`, cache cold), spawn a fresh scoped `Sonnet 5.6 (low)` fixer with exact `file:line` targets. Keep production code and heavy integration test harnesses in **separate** Sonnet coders so each finishes `<100k` with 0 compactions.

---

## Numbered Tasks

### Task 1: Preconditions, Baseline Check & Small Phase 9 Carryovers
- **Suggested tier:** `Haiku 5.5` (`model: "haiku"`, `effort: "low"`, `general-purpose`) for one synchronous read-only baseline check (`git status --short`, `git log -n 3 --oneline`, Docker check, `check_openapi.py`, `dotnet build`), then main session (or a tiny `Sonnet 5.6 (low)` edit) applies the 2 tiny Phase 9 carryovers and inspects the diff inline.
- **Exact files to edit:**
  - `PatientBooking.Api.Application/Features/Auth/ResetPassword/ResetPasswordDto.cs` (add `[MaxLength(PasswordPolicy.MaximumUtf16Length)]` on `NewPassword`, matching `RegisterDto` / `PasswordPolicy`).
  - `PatientBooking.Api.Infrastructure/Messaging/RabbitMqConnectionProviderLoggerExtensions.cs` (fix `"unreacehable"` -> `"unreachable"` on EventId `3200`).
  - `PatientBooking.Api.Infrastructure/Messaging/RabbitMqConnectionProvider.cs` (avoid dumping full exception stack traces on expected RabbitMQ absence during non-messaging runs while keeping message/endpoint context at Warning).
- **Files NOT to touch:** `AGENTS.md`, `.claude/settings.local.json`, `.codex/config.toml`, `PatientBooking.Api/Features/**`.
- **Concrete invariants & constraints:**
  - Verify `docs/openapi/v1.json` stays at 45 operations and `scripts/check_openapi.py` passes `0` findings (check whether adding `[MaxLength]` to `ResetPasswordDto.NewPassword` is non-breaking in `check_openapi.py`; if `check_openapi.py` flags `changed-property-type` because of `maxLength` — wait: verify empirically immediately after building! If `check_openapi.py` flags `maxLength` change on `ResetPasswordDto`, keep FluentValidation max-length check in `ResetPasswordDtoValidator` instead of the attribute so `approved-breaking-changes.json` stays empty!).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json
  ```

### Task 2: Domain Lifecycle State Machine, Duration Rules & Zero-Docker Domain Tests
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "medium"`) implementer (batches all edits, builds, formats, runs zero-Docker `BookingTests` + `DomainPropertyTests`) -> inline spec check + fresh `Sonnet 5.6 (medium)` quality review -> post-fix `Haiku 5.5 (low)` re-check on zero-Docker tests.
- **Exact files to create or edit:**
  - Create: `PatientBooking.Api.Common/Enums/BookingStatus.cs` (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, `NoShow` — check existing namespace in `PatientBooking.Api.Common` to match `LineItemType`).
  - Edit: `PatientBooking.Api.Domain/BookingErrors.cs` (add `InvalidStatusTransition` as `ConflictError("bookings.invalid-status-transition", ...)` and `InvalidDuration` as `BadRequestError("bookings.invalid-duration", ...)`).
  - Edit: `PatientBooking.Api.Domain/Booking.cs`:
    - Constants: `DefaultDurationMinutes = 30`, `MinimumDurationMinutes = 15`, `MaximumDurationMinutes = 120`, `DurationStepMinutes = 15`.
    - Properties: `Status` (`private set`, default `BookingStatus.Scheduled`), `AppointmentEndUtc` (`init`), `CheckedInAtUtc` (`private set`), `ConsultationStartedAtUtc` (`private set`), `CompletedAtUtc` (`private set`).
    - `public static AppError? ValidateDuration(int durationMinutes)` (must be in `[15, 120]` and `% 15 == 0`).
    - Update `Booking.Create(..., int durationMinutes = DefaultDurationMinutes)` computing `AppointmentEndUtc = appointmentStartUtc.AddMinutes(durationMinutes)` (guard `ValidateDuration` -> `ArgumentOutOfRangeException` on programmer error, keeping `Booking.Create` backward-compatible for callers omitting duration).
    - Update `Cancel(DateTimeOffset now)`: if `Status == BookingStatus.Cancelled || DeletedAtUtc is not null` -> `AlreadyCancelled`; if `Status != BookingStatus.Scheduled` -> `InvalidStatusTransition`; if `AppointmentStartUtc - now < MinimumCancellationNotice` -> `CancellationWindowClosed`; sets `Status = Cancelled`, `UpdatedAtUtc = now`, `DeletedAtUtc = now`, marks `LineItems` deleted.
    - Add `CheckIn(DateTimeOffset now)` (`Scheduled` & `DeletedAtUtc is null` -> `CheckedIn`, sets `CheckedInAtUtc`), `StartConsultation(DateTimeOffset now)` (`CheckedIn` -> `InConsultation`, sets `ConsultationStartedAtUtc`), `Complete(DateTimeOffset now)` (`InConsultation` -> `Completed`, sets `CompletedAtUtc`), `MarkNoShow(DateTimeOffset now)` (`Scheduled` & `DeletedAtUtc is null` & `now >= AppointmentStartUtc` -> `NoShow`, leaves `DeletedAtUtc = null`).
  - Edit: `PatientBooking.Api.Tests/BookingTests.cs` (or create if absent) and `PatientBooking.Api.Tests/DomainPropertyTests.cs` (fuzz every `(BookingStatus, action, timestamp)` transition pair and duration boundary with `CsCheck`).
- **Files NOT to touch:** `PatientBooking.Api.Infrastructure/**`, `PatientBooking.Api/Features/**`.
- **Concrete invariants & constraints:**
  - Domain stays 100% free of `Npgsql`, `EF Core`, and `Microsoft.AspNetCore.*` (proven by `ArchitectureTests`).
  - All zero-Docker tests pass (`BookingTests`, `DomainPropertyTests`, `ArchitectureTests`).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -c Release
  dotnet format PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj --verify-no-changes
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*DomainPropertyTests*"
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  ```

### Task 3: PostgreSQL 18 Partial GiST Migration, Shadow `xmin`, `IPersistenceErrorClassifier` & OID-Safe `BookingPlacement` *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "high"`, load `ef-core` skill) implementer (batches edits, generates `AddBookingLifecycleAndRangeExclusion`, builds, formats, checks `has-pending-model-changes`, dumps `dotnet ef migrations script` to scratch) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.6 (medium)` quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh` on shared temp brief written via `Write` tool, `[cross-agent 1-2/18]`, auditing migration SQL, `lock_timeout`, backfill, `EX_Bookings_ClinicId_AppointmentPeriod`, shadow `xmin`, and OID-safe `Idempotency-Key` replay on `23P01`/`23505`) -> fix loop (warm coder if `<4.5 min` & `<130k`, else fresh `Sonnet 5.6 (low)` fixer) -> dedicated post-fix `Haiku 5.5 (low)` re-check (`build`, `format`, `has-pending-model-changes`, `StaticSqlScanner` via `ArchitectureTests`).
- **Exact files to create or edit:**
  - Create: `PatientBooking.Api.Application/Abstractions/Persistence/IPersistenceErrorClassifier.cs` and `PersistenceConflictKind.cs` (`None`, `BookingSlotConflict`, `IdempotencyKeyConflict`, `BookingNumberConflict`, `FirstTimeBookingConflict`).
  - Create: `PatientBooking.Api.Infrastructure/Persistence/PostgresErrorClassifier.cs` (inspects inner `PostgresException`: `23P01` on `EX_Bookings_ClinicId_AppointmentPeriod`, `23505` on `IX_Bookings_PatientId_IdempotencyKey`, `IX_Bookings_ClinicId_AppointmentDateUtc_BookingNumber`, `IX_Bookings_PatientId_ClinicId`), register in `InfrastructureModule.cs`.
  - Edit: `PatientBooking.Api.Infrastructure/Persistence/Configurations/BookingConfiguration.cs`:
    - Map `Status` (`HasConversion<string>().HasMaxLength(32).HasDefaultValue(BookingStatus.Scheduled)` or explicit string conversion).
    - Map `AppointmentEndUtc`, `CheckedInAtUtc`, `ConsultationStartedAtUtc`, `CompletedAtUtc`.
    - Add shadow `builder.Property<uint>("xmin").IsRowVersion();`.
    - Add check constraint `CK_Bookings_AppointmentEndAfterStart` (`"AppointmentEndUtc" > "AppointmentStartUtc"`).
    - Add shadow generated stored column `AppointmentPeriod` (`tstzrange`, `HasComputedColumnSql("tstzrange(\"AppointmentStartUtc\", \"AppointmentEndUtc\", '[)')", stored: true)`).
    - Remove `HasIndex(b => new { b.ClinicId, b.AppointmentStartUtc })`.
    - Add filtered board index `HasIndex(b => new { b.ClinicId, b.AppointmentDateUtc }).HasFilter("\"DeletedAtUtc\" IS NULL")` (for `GetClinicBoard` and queue queries).
  - Create (via local `dotnet tool restore` + `dotnet ef migrations add AddBookingLifecycleAndRangeExclusion --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api`, fixing leading `_` class name per Lesson 15):
    - `Up()`: `SET LOCAL lock_timeout = '10s';`, `CREATE EXTENSION IF NOT EXISTS btree_gist;`, add nullable/default columns, backfill `"Status"` (`'Cancelled'` if `"DeletedAtUtc" IS NOT NULL` else `'Scheduled'`) and `"AppointmentEndUtc" = "AppointmentStartUtc" + interval '30 minutes'`, alter `"AppointmentEndUtc"` `NOT NULL`, add check constraint `CK_Bookings_AppointmentEndAfterStart`, add generated stored `"AppointmentPeriod"`, run fail-loud `DO $$ ... RAISE EXCEPTION` overlap check across `"DeletedAtUtc" IS NULL AND "Status" <> 'NoShow'`, drop `IX_Bookings_ClinicId_AppointmentStartUtc`, create `EX_Bookings_ClinicId_AppointmentPeriod` (`EXCLUDE USING gist ("ClinicId" WITH =, "AppointmentPeriod" WITH &&) WHERE ("DeletedAtUtc" IS NULL AND "Status" <> 'NoShow')`), create board index.
    - `Down()`: drop `EX_Bookings_ClinicId_AppointmentPeriod`, restore `IX_Bookings_ClinicId_AppointmentStartUtc`, drop board index / generated column / check / lifecycle columns (do NOT drop `btree_gist`).
  - Edit: `PatientBooking.Api.Application/Features/Bookings/CreateBooking/CreateBookingDto.cs`, `CreateBookingDtoValidator.cs`, `CreateBookingHandler.cs`; `CreateClinicBooking/CreateBookingForPatientDto.cs`, `CreateBookingForPatientDtoValidator.cs`, `CreateClinicBookingHandler.cs`:
    - Add optional `int? DurationMinutes { get; set; }` (with XML `<summary>` for OpenAPI!).
    - Update validators: allow 15-minute start boundaries (`Minute: 0 or 15 or 30 or 45, Second: 0, Millisecond: 0`), validate `DurationMinutes` when non-null (`[15, 120]` and `% 15 == 0`).
  - Edit: `PatientBooking.Api.Application/Features/Bookings/Common/BookingPlacement.cs`:
    - Accept `int? durationMinutes = null` (resolve to `Booking.DefaultDurationMinutes`, validate `Booking.ValidateDuration`).
    - Update `ValidateAppointmentSlotAsync` to check full `[Start, End)` stays on the same UTC date and `endTime <= h.CloseTime` (and `startTime >= h.OpenTime`).
    - Update `SaveChangesAsync` `catch (DbUpdateException ex)`: classify via `IPersistenceErrorClassifier`. On ANY recognized placement conflict (`BookingSlotConflict`, `IdempotencyKeyConflict`, `BookingNumberConflict`, `FirstTimeBookingConflict`), first dispose/rollback the failed tx, call `ChangeTracker.Clear()`, and run `FindByIdempotencyKeyAsync(idempotencyKey, patientId, ct)`. If found -> immediately return `Success<GetBookingDto>(existing)`! Otherwise: `BookingSlotConflict` -> return `BookingErrors.SlotUnavailable` (0 retries); `BookingNumberConflict` or `FirstTimeBookingConflict` -> retry up to `MaxBookingNumberAttempts`; `IdempotencyKeyConflict` with no row -> return `BookingErrors.SlotUnavailable`; `None` -> rethrow!
    - Also project `Patient.UserId` in the post-insert lookup (ready for Task 4 realtime notification).
- **Files NOT to touch:** `PatientBooking.Api/Program.cs`, `PatientBooking.Api.Tests/**` (except compilation fixes if a constructor signature changed, though default params should keep existing tests compiling).
- **Concrete invariants & constraints:**
  - `dotnet ef migrations has-pending-model-changes` reports no pending changes.
  - `ArchitectureTests` (`StaticSqlScanner` + ArchUnitNET) passes with 0 violations (`Application` has 0 `Npgsql` refs).
  - `scripts/check_openapi.py` passes with 0 unapproved breaking changes (optional `durationMinutes` is additive, non-required).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet tool restore
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json
  ```

### Task 4: Raw `Npgsql` Clinic Board Store, 5 Staff Slices, Realtime Ports, Revocation Hooks & 5 Minimal API Endpoints
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "high"`, load `minimal-api` skill) implementer (batches all edits, wires no-op/default realtime implementations temporarily OR coordinates cleanly with Task 5; better: add lightweight `NullClinicOperationsNotifier` / `NullUserConnectionRevoker` fallback in `ApiModule` ONLY if needed for standalone build before Task 5 replaces them, so Task 4 compiles and passes `check_openapi.py` 50 ops independently!) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.6 (medium)` quality review (+ single `high` external review `[cross-agent 3/18]` since >5 files / >150 lines) -> fix loop -> post-fix `Haiku 5.5 (low)` re-check (`build`, `format`, `check_openapi.py` 50 ops, `ArchitectureTests`).
- **Exact files to create or edit:**
  - Create ports under `PatientBooking.Api.Application/Abstractions/Realtime/`:
    - `IClinicOperationsNotifier.cs` (`PublishBookingStateChanged(...)`, `PublishQueuePositionsUpdated(...)`, `PublishClinicBoardDirty(int clinicId, DateOnly date)` — all synchronous non-blocking enqueue methods returning `void` or `ValueTask` that never throw or block HTTP writes!)
    - `IUserConnectionRevoker.cs` (`ValueTask RevokeUserConnectionsAsync(string userId, CancellationToken ct)`)
    - Notification record contracts (zero PII): `BookingStateChangedNotification`, `QueuePositionNotification`.
  - Create raw `Npgsql` board store:
    - `PatientBooking.Api.Application/Abstractions/Persistence/IClinicBoardReadStore.cs`
    - `PatientBooking.Api.Application/Features/Bookings/GetClinicBoard/` (`ClinicBoardDto.cs`, `ClinicBoardSlotDto.cs`, `GetClinicBoardHandler.cs` reusing `HybridCache` clinic operating hours + `IClinicBoardReadStore`, zero PII — omit `PatientId`, `PatientFullName`, `MedicalRecordNumber`, email!).
    - `PatientBooking.Api.Infrastructure/Persistence/ClinicBoardReadStore.cs` (raw `Npgsql`, quoted PascalCase identifiers passing `StaticSqlScanner`, single round-trip query over `"Bookings"` WHERE `"ClinicId" = @clinicId AND "AppointmentDateUtc" = @date AND "DeletedAtUtc" IS NULL ORDER BY "AppointmentStartUtc", "Id"`, computing 1-based `QueuePosition` among `Status = 'CheckedIn'` ordered by `("CheckedInAtUtc", "Id")`; register in `InfrastructureModule.cs`).
  - Create shared transition helper & DTO under `PatientBooking.Api.Application/Features/Bookings/Common/`:
    - `BookingLifecycleDto.cs` (zero PII: `BookingId`, `ClinicId`, `BookingNumber`, `Status`, `AppointmentStartUtc`, `AppointmentEndUtc`, `CheckedInAtUtc`, `ConsultationStartedAtUtc`, `CompletedAtUtc`).
    - `BookingRealtimePublisher.cs` (shared helper in `Features/Bookings/Common/` computing updated `QueuePosition` for remaining `CheckedIn` bookings of `(clinicId, date)` and calling `IClinicOperationsNotifier` strictly **after** `SaveChangesAsync`/`CommitAsync` succeeds!).
  - Edit: `PatientBooking.Api.Application/Features/Bookings/Common/GetBookingDto.cs` and `BookingProjections.cs`:
    - Add non-`required` optional init properties `AppointmentEndUtc` and `Status` on `GetBookingDto` (keep 9 existing positional params untouched so `check_openapi.py` reports 0 breaking changes!) and populate both centrally in `BookingProjections.ProjectToGetBookingDto()`.
  - Create 4 staff transition slices under `PatientBooking.Api.Application/Features/Bookings/`:
    - `CheckInBooking/CheckInBookingHandler.cs`
    - `StartConsultation/StartConsultationHandler.cs`
    - `CompleteBooking/CompleteBookingHandler.cs`
    - `MarkNoShow/MarkNoShowHandler.cs`
    - **CRITICAL IDOR RULE:** Every handler queries `b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null`, projects `Patient.UserId` in the same query/lookup, applies the domain method, calls `SaveChangesAsync(ct)` (protected by shadow `xmin` -> `409 database.concurrency-conflict`), and ONLY post-save publishes realtime notifications!
  - Edit existing booking write handlers to publish post-commit notifications:
    - `BookingPlacement.cs` (post-`CommitAsync`: publish `BookingStateChanged` + `ClinicBoardDirty`)
    - `CancelBookingHandler.cs` and `CancelClinicBookingHandler.cs` (project `Patient.UserId`, post-`SaveChangesAsync`: publish `BookingStateChanged` + `QueuePositionsUpdated` if applicable + `ClinicBoardDirty`)
  - Wire post-commit `IUserConnectionRevoker.RevokeUserConnectionsAsync(userId, ct)` into:
    - `PatientBooking.Api.Application/Features/Employees/DeleteEmployee/DeleteEmployeeHandler.cs` (post-`CommitAsync`)
    - `PatientBooking.Api.Application/Features/Employees/UpdateEmployee/UpdateEmployeeHandler.cs` (post-`SaveChangesAsync`, ONLY when `ClinicId` changed so reassigned employees immediately lose stale clinic groups/streams!)
    - `PatientBooking.Api.Application/Features/Auth/Common/AccountDeletion.cs` (covers both `DeleteAccountHandler` and `DeleteUserHandler`, both soft-delete and hard-delete, strictly after `UpdateAsync`/`DeleteAsync` succeeds!)
    - `PatientBooking.Api.Application/Features/Auth/RevokeSession/RevokeSessionHandler.cs` (post-`SaveChangesAsync` when a token was revoked)
  - Edit: `PatientBooking.Api.Application/ApplicationModule.cs` (register the 5 new slice handlers + `BookingRealtimePublisher` explicitly).
  - Create 5 `IEndpoint` classes under `PatientBooking.Api/Features/Bookings/` (all `.RequireAuthorization(AuthorizationPolicies.AdminOrEmployee)`, full XML/OpenAPI `.WithName`/`.WithSummary`/`.WithDescription`/`.ProducesProblem(...)`):
    - `CheckInBookingEndpoint.cs` (`POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/check-in`)
    - `StartConsultationEndpoint.cs` (`POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/start`)
    - `CompleteBookingEndpoint.cs` (`POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/complete`)
    - `MarkNoShowEndpoint.cs` (`POST /api/clinic/{clinicId:int}/booking/{bookingId:int}/no-show`)
    - `GetClinicBoardEndpoint.cs` (`GET /api/clinic/{clinicId:int}/board`, query param `DateOnly date`)
  - Edit: `PatientBooking.Api/Json/ApiJsonSerializerContext.cs` (register `BookingLifecycleDto`, `ClinicBoardDto`, `ClinicBoardSlotDto`, `BookingStatus`, and any new HTTP DTO types).
  - Register temporary no-op implementations of `IClinicOperationsNotifier` & `IUserConnectionRevoker` in `ApiModule.cs` (replaced immediately in Task 5) so Task 4 builds and passes OpenAPI checks cleanly.
- **Files NOT to touch:** `PatientBooking.Api/Program.cs` (Task 5), `PatientBooking.ServiceDefaults/**` (Task 5), `PatientBooking.Api.Tests/**` (Task 6/7).
- **Concrete invariants & constraints:**
  - `scripts/check_openapi.py` passes `0` findings with **50** operations (`3.2.0`) and **0** unapproved breaking changes.
  - `get_endpoint_map` reports **50** `minimal-api` routes, **0** unmarked auth.
  - `ArchitectureTests` confirms `Application` has 0 SignalR / AspNetCore / Infrastructure refs and `StaticSqlScanner` passes `ClinicBoardReadStore`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  ```

### Task 5: SignalR 11 Hub, MessagePack, Valkey Backplane, CORS/Auth/Rate-Limit Hardening & OTel *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "high"`) implementer (batches all SignalR, security, CORS, backplane, and ServiceDefaults edits; runs build, format, `check_openapi.py`, vulnerability scan, and `ArchitectureTests`) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.6 (medium)` quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh` on shared temp brief written via `Write` tool, `[cross-agent 4-5/18]`, auditing `Program.cs` CORS/JWT/rate-limit changes, `OnAuthenticationRefresh` + `ExpiresUtc` + `LockoutEnd`, `SubUserIdProvider`, `UserConnectionRegistry` + `RevokeUser` race, `StreamClinicBoard` cancellation on refresh & per-user/stream caps, `ClinicBoardInvalidationBus` subscribe-before-snapshot + Valkey `BoardDirty`, fail-open backplane isolation, and `ServiceDefaults` OTel wiring) -> fix loop (fresh `Sonnet 5.6 (low)` fixer if >5 min elapsed) -> dedicated post-fix `Haiku 5.5 (low)` re-check (`build`, `format`, `check_openapi.py`, vulnerable packages, `ArchitectureTests`).
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props`:
    - Add `Microsoft.AspNetCore.SignalR.Protocols.MessagePack` `11.0.1`
    - Add `Microsoft.AspNetCore.SignalR.StackExchangeRedis` `11.0.1`
    - Add `Microsoft.AspNetCore.SignalR.Client` `11.0.1`
    - Pin `MessagePack` `2.5.307` and `MessagePack.Annotations` `2.5.307` (verify 0 NU190x on restore!).
  - Edit: `PatientBooking.Api/PatientBooking.Api.csproj` (version-less `<PackageReference>` for `Protocols.MessagePack`, `StackExchangeRedis`, `MessagePack.Annotations`).
  - Create `PatientBooking.Api/Realtime/Contracts/` (all `[MessagePackObject]` + integer `[Key(n)]`, zero PII, also listed in `ApiJsonSerializerContext` if needed):
    - `BookingStateChangedEvent.cs`
    - `QueuePositionUpdatedEvent.cs`
    - `ClinicBoardUpdatedEvent.cs`
    - `ClinicBoardSnapshotDto.cs` & `ClinicBoardSlotSnapshotDto.cs` (zero PII; verified MessagePack `2.5.307` round-trip!)
  - Create `PatientBooking.Api/Realtime/`:
    - `IClinicOperationsClient.cs` (`BookingStateChanged`, `QueuePositionUpdated`, `ClinicBoardUpdated`)
    - `SubUserIdProvider.cs` (`IUserIdProvider` reading `JwtRegisteredClaimNames.Sub`)
    - `UserConnectionRegistry.cs` (thread-safe tracking of active `HubCallerContext` connections per `userId`, per-user connection cap = 5, per-connection active stream cap = 3, per-stream `(clinicId, CancellationTokenSource)` tracking, cleanup via `ConnectionAborted` + `OnDisconnectedAsync`, `AbortUserAsync(userId)` + `CancelUnauthorizedStreams(connectionId, allowedClinicId, isAdmin)`)
    - `ValkeyRealtimeBackplaneChannel.cs` (optional lightweight fail-open pub/sub subscriber/publisher on dedicated `ConnectionMultiplexer` when `ConnectionStrings:cache` is configured and `!isBuildTimeOpenApi && !migrateOnly`: publishes/subscribes `PatientBooking.SignalR.RevokeUser` and `PatientBooking.SignalR.BoardDirty`, swallows/logs transient Redis errors so HTTP writes never fail; cleanly skipped/no-op when Valkey is unset)
    - `ClinicBoardInvalidationBus.cs` (in-process per-`(clinicId, date)` subscriber registry using 1-slot bounded `Channel<bool>` (`Capacity = 1, DropOldest`) per subscriber, fed by both local `PublishClinicBoardDirty` and Valkey `BoardDirty` pub/sub)
    - `ChannelClinicOperationsNotifier.cs` (`IClinicOperationsNotifier`, non-blocking `TryWrite` into bounded `Channel<RealtimeDispatchItem>` (`Capacity = 1024, DropOldest`, warning log on drop) + immediate local/Valkey dirty signal)
    - `RealtimeDispatchService.cs` (`BackgroundService` draining `Channel<RealtimeDispatchItem>` and calling `IHubContext<ClinicOperationsHub, IClinicOperationsClient>` with `Clients.Groups("admins", $"clinic:{clinicId}")` and `Clients.User(patientUserId)`, catching/logging dispatch errors without crashing the host)
    - `UserConnectionRevoker.cs` (`IUserConnectionRevoker`: calls local `UserConnectionRegistry.AbortUserAsync(userId)` + publishes Valkey `RevokeUser` when configured)
    - `ClinicOperationsHub.cs` (`[Authorize]`, `Hub<IClinicOperationsClient>`:
      - `OnConnectedAsync()`: enforce per-user cap & register in `UserConnectionRegistry` BEFORE DB query (closing revoke race), query active non-deleted/non-locked-out user + role/clinic from DB (if revoked/deleted -> `Context.Abort()`), join `"admins"` (Admin) or `$"clinic:{clinicId}"` (active Employee), wrap group calls cleanly on backplane hiccup.
      - `OnDisconnectedAsync(Exception?)`: unregister connection & cancel any active streams.
      - `OnAuthenticationRefreshedAsync()`: re-query DB for current role & active `Employee.ClinicId`, reconcile `"admins"` / `$"clinic:{clinicId}"` groups (removing stale clinic/admin groups), and call `UserConnectionRegistry.CancelUnauthorizedStreams(...)` so reassigned/demoted staff lose live streams immediately!
      - `StreamClinicBoard(int clinicId, DateOnly date, CancellationToken ct)`: authorize `Admin` or active `Employee` for `clinicId` (else throw `HubException("Forbidden")`), acquire per-connection stream slot (max 3 -> else `HubException`), subscribe to `ClinicBoardInvalidationBus` **BEFORE** fetching the initial snapshot, yield initial snapshot, then await coalesced dirty signals (or periodic reconcile / cancellation) and yield updated snapshots.)
    - `RealtimeModule.cs` (wires `AddSignalR().AddMessagePackProtocol()`, conditional fail-open `.AddStackExchangeRedis(...)` with `AbortOnConnectFail = false`, 500ms connect/sync/async timeouts, `BacklogPolicy.FailFast`, `ChannelPrefix = RedisChannel.Literal("PatientBooking.SignalR")`, `SubUserIdProvider`, singletons, `RealtimeDispatchService` skipped on `isBuildTimeOpenApi || migrateOnly`, and `MapClinicOperationsHub(WebApplication app)`).
  - Edit: `PatientBooking.Api/ApiModule.cs`:
    - Add `public const string SignalRCorsPolicyName = "SignalRCors";`
    - In `ConfigureCors`: register both `ApiCors` (same origins, no credentials) and `SignalRCors` (same validated `Cors:AllowedOrigins` + `.AllowAnyMethod().AllowAnyHeader().AllowCredentials()` ONLY when `origins.Count > 0`, fail closed when empty).
    - Attach `.RequireCors(CorsPolicyName)` to the `MapApi()` root route group.
    - Remove temporary Task 4 no-op realtime registrations in favor of `RealtimeModule`.
  - Edit: `PatientBooking.Api/Program.cs`:
    - In `JwtBearerEvents`:
      - Add `OnMessageReceived`: if `Request.Path.StartsWithSegments("/hubs/clinic-ops", StringComparison.OrdinalIgnoreCase)` and `Authorization` header is absent and `access_token` query is non-empty -> set `context.Token = accessToken`.
      - In `OnTokenValidated`: check `u.DeletedAtUtc == null && (u.LockoutEnd == null || u.LockoutEnd <= now)` (matching `OnAuthenticationRefresh`), AND ensure `context.Properties.ExpiresUtc ??= new DateTimeOffset(DateTime.SpecifyKind(context.SecurityToken.ValidTo, DateTimeKind.Utc));`.
    - In `GlobalLimiter`: partition `/hubs` paths (`hub:<ip>`, e.g., `PermitLimit = 30`, `Window = 1m`, `QueueLimit = 0`) separately from REST (`api:<ip>`, existing `100/1m`, `QueueLimit = 10`).
    - Change `app.UseCors(ApiModule.CorsPolicyName);` to `app.UseCors();` (parameterless, paired with `.RequireCors(ApiCors)` on `MapApi()` and `.RequireCors(SignalRCors)` on `MapHub`).
    - Call `builder.Services.AddRealtime(builder.Configuration, isBuildTimeOpenApi, migrateOnly)` and `app.MapClinicOperationsHub()` (configuring `CloseOnAuthenticationExpiration = true`, `EnableAuthenticationRefresh = true`, `MaximumAuthenticationExpiration`, `AllowStatefulReconnects = true`, `OnAuthenticationRefresh` checking matching `PreviousUser`/`NewUser` `"sub"` + plain `AsNoTracking()` DB check for active non-deleted non-locked-out user, `.RequireCors(ApiModule.SignalRCorsPolicyName)`, `.RequireAuthorization()`, and `.ExcludeFromDescription()` if needed so zero `/hubs` paths appear in OpenAPI).
  - Edit: `PatientBooking.ServiceDefaults/ServiceDefaultsExtensions.cs`:
    - `WithTracing`: add `.AddSource("Microsoft.AspNetCore.SignalR.Server")`.
    - `WithMetrics`: add `.AddMeter("Microsoft.AspNetCore.Http.Connections")`.
- **Files NOT to touch:** `PatientBooking.Api.Domain/**`, `PatientBooking.Api.Application/**` (unless a tiny port signature tweak is needed), `PatientBooking.Api.Tests/**` (Task 7).
- **Concrete invariants & constraints:**
  - `docs/openapi/v1.json` stays at **50** operations with **zero** `/hubs` paths and `scripts/check_openapi.py` exits `0`.
  - `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` reports 0 vulnerabilities.
  - API starts cleanly both WITH `ConnectionStrings:cache` (Valkey up or temporarily unreachable) and WITHOUT `ConnectionStrings:cache`, and `--migrate` exits cleanly without connecting to Valkey or starting `RealtimeDispatchService`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  ```

### Task 6: Booking Lifecycle, Partial GiST & OID-Safe Idempotency Integration Tests
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "medium"`, load `aspnet-testing` skill) implementer (dedicated test-harness coder, stays `<100k` with 0 compactions; runs build, format, and filtered test class) -> inline spec check + fresh `Sonnet 5.6 (medium)` quality review -> post-fix `Haiku 5.5 (low)` re-check running `BookingLifecycleAndGistTests` + `ArchitectureTests`.
- **Exact files to create or edit:**
  - Create: `PatientBooking.Api.Tests/BookingLifecycleAndGistTests.cs` (using existing `BookingEndpointCollection` / `BookingEndpointTestFixture` on real `postgres:18.7-alpine` Testcontainer):
    1. Overlap `[10:15, 10:45)` vs `[10:00, 10:30)` rejected `409` (`bookings.slot-unavailable`, `23P01`); adjacent `[10:30, 11:00)` succeeds `200`; booking extending past clinic `CloseTime` rejected `409` (`bookings.clinic-closed`).
    2. `Cancel` frees slot immediately and rejects non-`Scheduled` bookings (`409 bookings.invalid-status-transition`).
    3. `NoShow` before `AppointmentStartUtc` rejected (`409 bookings.invalid-status-transition`); `NoShow` at/after start succeeds (`200 BookingLifecycleDto`), stays visible on `GET /api/clinic/{clinicId}/board`, and frees the GiST slot for re-booking!
    4. Full happy path `Scheduled -> CheckIn -> StartConsultation -> Complete` returns `200 BookingLifecycleDto` with timestamps, and `GetBooking`/`GetMyBookings` return additive `appointmentEndUtc` and `status`.
    5. Concurrent identical `Idempotency-Key` race (2+ parallel `POST /api/Booking` calls for the exact same slot & key): both return `200` with the exact same `BookingId` / `BookingNumber` (proves OID-safe replay even when `23P01` or `BookingNumber` `23505` fires before `IX_Bookings_PatientId_IdempotencyKey`!).
    6. Cross-clinic IDOR test: Employee of Clinic A calling `POST /api/clinic/{clinicA}/booking/{clinicBBookingId}/check-in` receives `404 bookings.not-found`, and calling `/api/clinic/{clinicB}/...` receives `403`.
    7. Concurrent `xmin` transition conflict (simulated stale update / parallel transitions on the same booking) returns `409` (`database.concurrency-conflict` or `bookings.invalid-status-transition`) with consistent final state.
    8. `GET /api/clinic/{clinicId}/board?date=yyyy-MM-dd`: returns operating hours + active/no-show slots + deterministic 1-based `QueuePosition` ordered by `(CheckedInAtUtc, Id)`, contains **zero PII** (assert no patient name, MRN, email, or `patientId` in raw JSON body), and enforces `401`/`403` auth.
  - Edit: `PatientBooking.Api.Tests/ArchitectureTests.cs` (add positive-control-verified `ArchUnitNET` rule proving `Application` never references `Microsoft.AspNetCore.SignalR*` or `MessagePack*`, and `Domain` never references `Npgsql*`).
- **Files NOT to touch:** Production code unless a real bug is uncovered (if so, fix cleanly and note in review).
- **Concrete invariants & constraints:**
  - Zero weakened assertions on any of the 357 existing tests.
  - Pass `TestContext.Current.CancellationToken` everywhere.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -c Release
  dotnet format PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj --verify-no-changes
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*BookingLifecycleAndGistTests*"
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  ```

### Task 7: SignalR 11, MessagePack, Auth Refresh, Revocation, Redaction & Two-Instance Valkey Integration Tests *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "high"`, load `aspnet-testing` skill) implementer (dedicated SignalR test-harness coder, stays `<100k` with 0 compactions; runs build, format, and filtered `SignalRClinicOpsTests`) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.6 (medium)` quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh` on shared temp brief written via `Write` tool, `[cross-agent 6-7/18]`, verifying real runtime proof of auth expiration, `WithAuthenticationRefresh`, instant revocation, stream cancellation on reassignment, two-instance Valkey backplane + `BoardDirty` sync, CORS preflight/429, and OTel/Serilog zero-JWT redaction) -> fix loop (fresh `Sonnet 5.6 (low)` fixer) -> dedicated post-fix `Haiku 5.5 (low)` re-check running `SignalRClinicOpsTests`.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj` (version-less `<PackageReference>` for `Microsoft.AspNetCore.SignalR.Client`, `Microsoft.AspNetCore.SignalR.Protocols.MessagePack`, `MessagePack.Annotations`).
  - Create: `PatientBooking.Api.Tests/SignalRClinicOpsTests.cs` (using Testcontainers PostgreSQL `18.7-alpine` + `valkey/valkey:9.2.2-alpine` + `WebApplicationFactory<Program>` + `HubConnectionBuilder` — note: real Kestrel or `TestServer.CreateHandler()` + `WebSocketClient` for real WebSocket / LongPolling / MessagePack transport; verify `WithAuthenticationRefresh` works cleanly over TestServer or real ephemeral Kestrel loopback port!):
    1. Unauthenticated connection to `/hubs/clinic-ops` rejected (`401`).
    2. CORS test: preflight `OPTIONS /hubs/clinic-ops/negotiate` with configured origin returns `Access-Control-Allow-Credentials: true`; unconfigured origin gets no CORS headers; REST routes still return `ApiCors` (and 429 carries CORS headers without `Allow-Credentials`).
    3. Both JSON and MessagePack clients connect and receive `BookingStateChanged` + `ClinicBoardUpdated`; unit/integration assertion proves MessagePack serialized bytes are strictly smaller than JSON and round-trip cleanly with zero PII.
    4. Group isolation & patient notifications: Clinic A employee receives Clinic A events and NOT Clinic B events; Admin connected BEFORE Clinic C is created receives Clinic C events via `admins` group; Patient receives `QueuePositionUpdated` (via `SubUserIdProvider`) while another Patient receives nothing; Patient calling `StreamClinicBoard` receives `HubException` (`Forbidden`).
    5. `.NET 11` auth lifecycle: short-lived JWT (e.g. 2–3s expiry) with client `WithAuthenticationRefresh(...)` stays connected across expiry AND `OnAuthenticationRefreshedAsync()` updates clinic group / cancels unauthorized `StreamClinicBoard` stream on employee clinic reassignment; unrefreshed expired token closes connection (`CloseOnAuthenticationExpiration = true`).
    6. Instant revocation: `DeleteEmployee`, `DeleteUser`, `DeleteAccount`, `RevokeSession`, and `UpdateEmployee` (clinic change) immediately abort active WebSocket / cancel stream via `UserConnectionRegistry` (+ Valkey `RevokeUser` across two instances).
    7. Two-instance Valkey backplane proof: two `WebApplicationFactory` instances wired to the same PostgreSQL + Valkey containers — booking write on Instance A broadcasts `BookingStateChanged` to a MessagePack client connected to Instance B AND triggers a `StreamClinicBoard` snapshot push on Instance B via `BoardDirty` pub/sub.
    8. Token redaction proof: `ActivityListener` on `Microsoft.AspNetCore` captures `url.query` containing `access_token=REDACTED` (never raw JWT), and in-memory Serilog sink contains zero raw JWT strings.
    9. Write isolation proof: rolled-back booking write sends zero hub events; slow/failing hub or stopped Valkey container never stalls or fails HTTP booking writes (`200 OK` returns promptly).
- **Files NOT to touch:** Production code unless a real bug is uncovered during real integration testing.
- **Concrete invariants & constraints:**
  - All tests clean up `HubConnection` and `WebApplicationFactory` instances deterministically (`IAsyncDisposable`), zero hanging connections or port leaks.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -c Release
  dotnet format PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj --verify-no-changes
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*SignalRClinicOpsTests*"
  ```

### Task 8: `BenchmarkDotNet` MessagePack vs Source-Generated JSON Comparison
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "medium"`) implementer (adds `MessagePackVsJsonBenchmarks`, builds Release `0/0`, runs `--job short --filter "*MessagePack*"`, records exact payload byte size, ns/op, and B/op) -> inline spec check + post-fix `Haiku 5.5 (low)` build/format check confirming `dotnet test --list-tests` still excludes `PatientBooking.Benchmarks`.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Benchmarks/PatientBooking.Benchmarks.csproj` (add version-less `<PackageReference>` for `MessagePack` / `MessagePack.Annotations` and project reference to `PatientBooking.Api` if needed, OR benchmark equivalent `[MessagePackObject]` + `JsonSerializerContext` 60-slot `ClinicBoardSnapshotDto` — check `ArchitectureTests` `ReadProductionProjectGraph` excludes `PatientBooking.Benchmarks`).
  - Create: `PatientBooking.Benchmarks/MessagePackVsJsonBenchmarks.cs` (`[MemoryDiagnoser]` comparing MessagePack vs source-generated JSON serialization/deserialization on a 60-slot `ClinicBoardSnapshotDto`, plus printing exact UTF-8 JSON bytes vs MessagePack bytes).
- **Files NOT to touch:** `PatientBooking.Api/**`, `PatientBooking.Api.Tests/**`, `Dockerfile`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Benchmarks/PatientBooking.Benchmarks.csproj -c Release
  dotnet format PatientBooking.Benchmarks/PatientBooking.Benchmarks.csproj --verify-no-changes
  dotnet run --project PatientBooking.Benchmarks -c Release -- --job short --filter "*MessagePack*"
  ```

### Task 9: Documentation, ADR `013` & Protected `AGENTS.md` Close-Out Patch
- **Suggested tier:** Fresh `Sonnet 5.6` (`model: "sonnet"`, `effort: "medium"`) writer -> inline review in main session.
- **Exact files to create or edit:**
  - Create: `docs/realtime.md` (covers `/hubs/clinic-ops` auth, `access_token` query-string + native redaction, dual JSON/MessagePack protocol, groups, `StreamClinicBoard` streaming & `GET /api/clinic/{clinicId}/board` reconnect fallback, `.NET 11` `WithAuthenticationRefresh`, revocation & short-lived JWT window, per-user/stream caps, and Valkey backplane + sticky sessions for multi-instance).
  - Create: `docs/decisions/013-partial-gist-slots-and-signalr11-messagepack.md` (following `docs/decisions/template.md`: `btree_gist` non-superuser owner proof, two-column `AppointmentStartUtc`/`AppointmentEndUtc` + generated `tstzrange` + `NoShow`-excluding partial GiST, shadow `xmin` + OID-safe idempotency replay, raw `Npgsql` `ClinicBoardReadStore`, SignalR 11 + MessagePack `2.5.307` + `SubUserIdProvider` + `SignalRCors` split + `ClinicBoardInvalidationBus` + fail-open Valkey backplane + sticky-session requirement + short-lived JWT revocation tradeoff + `BenchmarkDotNet` results).
  - Edit: `docs/deployment.md` (Traefik native WebSocket support, `SignalRCors` using `CORS_ALLOWED_ORIGIN_0`, `AddBookingLifecycleAndRangeExclusion` manual prod `--migrate` note including `btree_gist` trusted extension + `lock_timeout = '10s'` + table-rewrite brief lock window, sticky sessions if ever scaling >1 API replica).
  - Edit: `docs/net11-modernization/phase-10.md` (fill `Completed Implementation & Empirical Results` with exact test count, benchmark table, OpenAPI 50 ops, commit SHA, and CI/staging run IDs).
  - Edit: `docs/net11-modernization-handoff.md` (mark Phase 10 `DONE`, update test floor, add new Phase 10 lessons).
- **Protected file note (DO NOT EDIT DIRECTLY):** `AGENTS.md` is blocked by repo `PreToolUse` hooks. Do NOT attempt to edit or bypass the hook; instead, print a clean unified diff patch for JP to apply to `AGENTS.md` (updating "Phases 1 to 10 done", 50 routes, `/hubs/clinic-ops` + SignalR/Valkey backplane operational invariant, and `docs/realtime.md` knowledge pointer).
- **Exact verification command:**
  ```powershell
  git diff --check
  ```

### Task 10: Final Phase 10 Verification Gate, Scoped Commit, Push & Staging Smoke
- **Suggested tier:** ONE batched synchronous `Haiku 5.5` (`model: "haiku"`, `effort: "low"`, `general-purpose`) gate command redirecting verbose logs to scratch files and returning exact summary metrics + main session runs `cwm-roslyn-navigator` (`get_workspace_status` -> `get_endpoint_map` + `detect_antipatterns`) + main session stages scoped paths, commits, runs `git push origin master`, and delegates `gh run watch` / staging verification to `Haiku 5.5 (low)`.
- **Concrete invariants & constraints (ALL must pass before pushing):**
  1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
  2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
  3. `python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json` -> exit `0`, `3.2.0`, **50** operations, 0 `/hubs` paths, 0 unapproved breaks.
  4. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
  5. `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` -> 0 vulnerable packages.
  6. `dotnet test PatientBooking.App.slnx` -> full Testcontainers PostgreSQL + Valkey + RabbitMQ + smtp4dev + zero-Docker suite green (`> 357` tests; exact MTP `total`/`failed`/`succeeded` + duration).
  7. Navigator (`Reloading: false`): `get_endpoint_map` -> **50** `minimal-api` routes, **0** unmarked auth; `detect_antipatterns` -> 0 high, 0 `AP009`.
  8. `0` discard arms over `AppError`/`Outcome`, `.claude/skills/` == `.agents/skills/`, pure LF everywhere (`git ls-files --eol` + untracked CR check), `PatientBooking.Api.exe` stopped.
  9. **Commit & push (authorized by `AGENTS.md` once checks pass):** Stage ONLY Phase 10 scoped files (NEVER `.claude/settings.local.json` or `.codex/config.toml`), commit cleanly on `master`, run `git push origin master`, and watch CI (`build` + `deploy-staging`) via `gh run watch`. Confirm staging (`staging-api.industrialhinterlands.cloud`) `/health/ready` `200` and `/openapi/v1.json` reports 50 operations. (Attempt local `aspire start --non-interactive --isolated` only if local TLS proxy no longer blocks it; otherwise record CI + staging smoke as the verified fallback.)
  10. **STOP FOR JP:** Present (a) full verification & staging evidence table, (b) the exact `AGENTS.md` close-out patch for JP to apply, and (c) production deploy approval + manual production `--migrate` reminder (`cd /app && dotnet PatientBooking.Api.dll --migrate` after taking a pre-migration `pg_dump` backup per `docs/deployment.md`).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  python scripts/check_openapi.py --spec docs/openapi/v1.json --approved docs/openapi/approved-breaking-changes.json
  dotnet tool restore
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  dotnet test PatientBooking.App.slnx
  ```
