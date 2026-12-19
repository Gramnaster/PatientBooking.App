# Phase 8 Execution Plan: PostgreSQL 18.7 Cutover, Mechanical Guardrails & Benchmark Baseline

Companion to [phase-8.md](phase-8.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Priority order: **Correctness > Security > Performance > Simplicity** (`.claude/rules/priorities.md`).
Execution mode: task-by-task under `/subagent-model-tiers` (Claude Code: **Sonnet 5.5 (`medium`)** main session with **Opus 5.5 Advisor** (`advisorModel: "opus"`), or **Opus 5.5 (`medium`)** with Advisor off; **Haiku 5.5 (`low`)** runs bounded lookups and synchronous single-shell gate checks; **Sonnet 5.5** (`low`/`medium`/`high`) writes scoped code/tests and runs routine quality reviews; high-stakes risk-list tasks run the **Parallel Dual `xhigh` Panel** of **GPT-6.3 Astra (`xhigh`)** via `codex exec` + **Gemini Neon (`xhigh`)** via `agy --settings "C:\Users\jocvi\.gemini\antigravity-cli\readonly-review.settings.json" --print-timeout 900s` against one shared temp brief, with Neon `xhigh` tie-break on direct technical conflict and partial-outage fallback to Astra solo / Opus Advisor / fresh Opus `high`; routine large off-risk diffs use a single `high` external call).

**Pre-session setup (Lesson 60):** Disable unused MCP servers (Chrome/browser, Figma, Cloudflare) before starting Claude Code to remove ~40k to 50k tokens of cold-start schema overhead per turn and keep Haiku 5.5 below its `100k` 5x price cliff.

## Settled Decisions

| # | Decision | Resolution |
|---|---|---|
| D1 | Database image & PG 18 volume layout | Pin `postgres:18.7-alpine` across `AppHost`, root `docker-compose.yml`, `docker/dev.compose.yaml`, and `Testcontainers.PostgreSql`. Verify official PG 18 `VOLUME` / `PGDATA` (`/var/lib/postgresql`, not `/var/lib/postgresql/data`) via `docker inspect` in Task 1. |
| D2 | Option C Compose & Aspire boundary | `PatientBooking.AppHost/AppHost.cs` is local Aspire 17 orchestration only (plain `Microsoft.NET.Sdk`, `AddDotnetProject`, explicit-start `migrator`). No `Aspire.Hosting.Docker` and no `aspire publish`. Root `docker-compose.yml` stays hand-written for Dokploy (ADR 008), and `docker/dev.compose.yaml` stays as the `dotnet watch` + Seq fallback. |
| D3 | Fresh migration & `EnableRetryOnFailure` | Replace the 20 SQL Server migrations with 1 baseline PostgreSQL migration (`InitialPostgres`), keeping manual `--migrate` mode. Do NOT enable `EnableRetryOnFailure()` (5 explicit `BeginTransactionAsync` sites + non-idempotent `UserManager` calls). Dropping the VPS `sqlserver-data` volume still requires JP's explicit approval. |
| D4 | Concurrency & error contracts | Replace `RefreshToken.RowVersion` (`byte[]`) with shadow `uint xmin` (`IsRowVersion()`). Map `DbUpdateConcurrencyException` and PG `40001`/`40P01` to RFC 9457 `409 Conflict` in `GlobalExceptionHandler`. Add `405 Method Not Allowed` to `Problems.WriteEmptyStatusProblemAsync` (which already covers `401`/`403`/`404`/`415`), preserving the `Allow` header. |
| D5 | Guardrail & benchmark packages | Use core `TngTech.ArchUnitNET 0.13.5` (NOT `TngTech.ArchUnitNET.xUnitV3`, which downgrades `xunit.v3.assert`), `CsCheck 5.0.2`, and `BenchmarkDotNet 0.15.8` in a standalone `PatientBooking.Benchmarks` console project outside `dotnet test`. |
| D6 | Central transitive pinning | Enable `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` in `Directory.Packages.props` and remove dummy `Microsoft.Bcl.Cryptography` `<PackageReference>` lines from `Application`, `Infrastructure`, and `AppHost` once restore and vulnerability checks confirm zero NU1903 warnings. |

## Global Invariants (Every Task)
- **Git boundary (overrides `plan-loop.md` feature-branch note):** Stay directly on `master`. Create no branches. Do NOT run `git commit`, `git push`, `git stash`, or `git reset`. Leave `.claude/settings.local.json` untouched.
- **Line endings:** LF everywhere (Lesson 20). Never introduce CRLF. Always use `Edit`/`Write` tools (never `sed` or inline Python) so repo `PostToolUse` hooks run.
- **Compiler bar:** `0 warnings / 0 errors` under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, and `<Features>runtime-async=on</Features>`. Format new C# files that trip `CURB0001` with `dotnet "$env:USERPROFILE\.nuget\packages\curb\0.7.2\tools\net10.0\curb.dll" format <file>` (Lesson 49).
- **Windows CLI:** Set `$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'` and `$env:ASPIRE_CLI_TELEMETRY_OPTOUT='1'`. Use `%LOCALAPPDATA%\Microsoft\WinGet\Links\aspire.exe` if `aspire` is not on `PATH`. Stop `PatientBooking.Api.exe` and `aspire` after every smoke run so build outputs are never locked.
- **Diagnostics authority:** `cwm-roslyn-navigator 0.15.0` cannot parse C# 15 `union`/`closed` (Lesson 22), so `dotnet build` is the diagnostics authority. Wait for `get_workspace_status` (`Reloading: false`) after any `.csproj` or `Directory.Build.props` edit, and verify `/health/live` + `/health/ready` via live HTTP requests (Lesson 48).
- **Subagent & cost discipline (`/subagent-model-tiers`):**
  - Always pass BOTH `model` and `effort` explicitly on every `Agent` call. Never pass `max` to subagents.
  - Reuse a warm Sonnet coder via `SendMessage` ONLY if `<4.5 min` elapsed since its last turn AND its context is `<130k`. After a slow cross-agent `xhigh` review (>5 min, cache cold), spawn a fresh scoped `Sonnet 5.5 (low)` fixer with exact `file:line` targets instead of re-warming a cold subagent.
  - **Advisor cost discipline:** Never call `Opus Advisor` for post-review triage when Astra/Neon already returned a clear verdict; tell Sonnet coders to inspect package XML docs/metadata directly instead of consulting Advisor on API syntax.
  - **Cross-agent session cap:** 18 total calls (`codex` + `agy` combined). Open every external call with one plain `[cross-agent N/18]` line. Run parallel dual `xhigh` panels concurrently with `run_in_background: true` (wait reactively; never poll with `sleep`/`Start-Sleep`).
  - **Haiku command runners:** Run synchronously inside ONE shell call (never spawn `Monitor` watchers), redirect full logs to a scratch file, extract exact summary lines (including MTP `total`, `failed`, `succeeded`, and duration), and run the post-fix Haiku re-check **once after review fixes land**.
- **Operational & Dokploy invariants (NON-NEGOTIABLE):**
  - Manual `--migrate` mode preserved (never auto-migrate at API startup; `ValidateOnStart` stays skipped in `--migrate` mode per Lesson 45).
  - `EmailOutboxMessage` -> `email-delivery` RabbitMQ quorum queue pipeline preserved verbatim; `api` starts even while RabbitMQ is down (`rabbitmq: condition: service_started`).
  - Data Protection purpose `"PatientBooking.Api.Domain.Security.PersonalDataProtector"`, app name `"PatientBooking.Api"`, and named VPS volume `api-keys:/app/keys` (mode 700 via `Dockerfile`) preserved without renaming.
  - 39 Minimal API routes (`IEndpoint` + `TypedResults`), 0 unmarked auth, 0 discard arms over `AppError`/`Outcome`, OpenAPI `3.2.0` byte-identical (39 ops, zero `/health` paths).
  - HSTS after `UseForwardedHeaders`, RFC 9457 ProblemDetails on empty `401`/`403`/`404`/`405`/`415`, fail-closed CORS, `App:PublicBaseUrl`, zstd/Brotli/Gzip (`EnableForHttps = true`), `.ShortCircuit()` health probes, self-contained tests without user secrets (Lesson 46).
  - External `dokploy-network` attached to `api` alongside `default`; PostgreSQL (`5432`) and AMQP (`5672`) unpublished; RabbitMQ management UI loopback-only (`127.0.0.1:15672:15672`); Lesson 59 RabbitMQ `hostname:` VPS caution preserved; zero literal secrets in repo/CI/YAML.
  - `.claude/skills/` and `.agents/skills/` stay byte-identical with zero Aspire skills copied into the repo.
- **Stop rule:** Stop after 3 failed tries at one problem and report to JP.

---

## Numbered Tasks

### Task 1: Preconditions, Baseline Snapshots & PG 18 Image Probe
- **Suggested tier:** `Haiku 5.5` (`model: "haiku"`, `effort: "low"`, `general-purpose`) for one batched synchronous read-only shell command (git status/HEAD check, Docker Desktop check, baseline `dotnet test`, `/openapi/v1.json` capture + SHA-256 + live `/health/live` & `/health/ready`, `docker inspect postgres:18.7-alpine` volume/PGDATA check); main session captures navigator baselines (`get_endpoint_map`, `detect_antipatterns`).
- **Exact files to create or edit:** None (strictly read-only).
- **Files NOT to touch:** Entire repository.
- **Concrete invariants & constraints:**
  - Confirm `HEAD` includes Phase 7 (`aa880b7` or later planning docs commit), `git status --short` is clean apart from `.claude/settings.local.json`, Docker Desktop is running, and baseline `dotnet test PatientBooking.App.slnx` passes (`144/144` MTP summary; if `MessagingTestFixture` hits Lesson 57 named-pipe timeout once, re-run full suite once before calling it red).
  - Save `/openapi/v1.json` to a scratch file outside the repo (record SHA-256) and stop `PatientBooking.Api.exe` immediately afterward.
  - Pull/inspect `postgres:18.7-alpine` (`docker inspect postgres:18.7-alpine --format '{{json .Config.Volumes}} {{json .Config.Env}}'`) to confirm the exact PG 18 mount path (`/var/lib/postgresql`) and `PGDATA`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  git status --short
  dotnet test PatientBooking.App.slnx
  docker pull postgres:18.7-alpine
  docker inspect postgres:18.7-alpine --format '{{json .Config.Volumes}} {{json .Config.Env}}'
  ```

### Task 2: Packages, Central Transitive Pinning, Npgsql DataSource, Error Mapping & `ServiceDefaults` Telemetry *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`) implementer (runs `dotnet build` and `dotnet format` only; skips full test suite since tests still target SQL Server until Task 4) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh` reading one shared temp brief, `[cross-agent 1-2/18]`, inspecting `NpgsqlDataSourceBuilder` lifecycle + `NoResetOnClose` safety + `GlobalExceptionHandler` `409` mapping + `Problems` `405` mapping + `EmailDeliveryConsumer` `23505`) -> fix loop (warm coder if `<4.5 min` & `<130k`, else fresh `Sonnet 5.5 (low)` fixer) -> dedicated post-fix `Haiku 5.5` (`low`) build/format/vulnerability re-check.
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props` (add `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>`, remove `Microsoft.EntityFrameworkCore.SqlServer`, `Microsoft.Data.SqlClient`, `OpenTelemetry.Instrumentation.SqlClient`; keep `Microsoft.Bcl.Cryptography` `11.0.1` centrally pinned; add `Npgsql.EntityFrameworkCore.PostgreSQL` `11.0.0`, `Npgsql.OpenTelemetry` `11.0.0`; defer `Testcontainers.PostgreSql` / `Aspire.Hosting.PostgreSQL` removal/addition or add them centrally now while keeping `.csproj` swaps cleanly scoped).
  - Edit: `PatientBooking.Api.Application/PatientBooking.Api.Application.csproj` (remove dummy `Microsoft.Bcl.Cryptography` `<PackageReference>`).
  - Edit: `PatientBooking.Api.Infrastructure/PatientBooking.Api.Infrastructure.csproj` (swap `Microsoft.EntityFrameworkCore.SqlServer` + `Microsoft.Data.SqlClient` + dummy `Microsoft.Bcl.Cryptography` for `Npgsql.EntityFrameworkCore.PostgreSQL`).
  - Edit: `PatientBooking.Api.Infrastructure/InfrastructureModule.cs` (configure `NpgsqlDataSourceBuilder` with `NoResetOnClose = true`, `MaxAutoPrepare = 128`, `AutoPrepareMinUsages = 2`, `MaxPoolSize = 64` as defaults when not already set in the connection string; register `NpgsqlDataSource` as singleton so DI disposes it cleanly; wire `AddDbContext<PatientBookingDbContext>((sp, options) => options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()))` with NO `EnableRetryOnFailure()`; ensure `WebApplicationFactory` `UseSetting` overrides resolve the test connection string cleanly).
  - Edit: `PatientBooking.ServiceDefaults/PatientBooking.ServiceDefaults.csproj` and `PatientBooking.ServiceDefaults/ServiceDefaultsExtensions.cs` (swap `OpenTelemetry.Instrumentation.SqlClient` for `Npgsql.OpenTelemetry`; wire `.AddNpgsql()` in `WithTracing` and `.AddNpgsqlInstrumentation()` in `WithMetrics`; keep `Microsoft.AspNetCore` and `RabbitMQ.Client.Publisher`/`Subscriber` untouched).
  - Edit: `PatientBooking.Api/BackgroundServices/EmailDeliveryConsumer.cs` (replace `using Microsoft.Data.SqlClient;` and `SqlException { Number: 2627 or 2601 }` at L161 with `Npgsql.PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }`).
  - Edit: `PatientBooking.Api/Handlers/GlobalExceptionHandler.cs` (and `GlobalExceptionHandlerLoggerExtensions.cs` if needed): map `DbUpdateConcurrencyException` and `PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }` (walking `InnerException` when wrapped in `DbUpdateException`) to RFC 9457 `409 Conflict` `ProblemDetails` with stable `extensions.code` (e.g. `database.concurrency-conflict`), logging at Warning rather than Error, while keeping all other exceptions at `500`.
  - Edit: `PatientBooking.Api/Errors/Problems.cs`: add `StatusCodes.Status405MethodNotAllowed` to `WriteEmptyStatusProblemAsync` alongside `401`/`403`/`404`/`415`, keeping `TryWriteAsync` and preserving the `Allow` header.
- **Files NOT to touch:** `PatientBooking.Api/Features/**`, `PatientBooking.Api.Infrastructure/Persistence/Migrations/**`, `PatientBooking.Api.Tests/**`, `PatientBooking.AppHost/**`, `docker-compose.yml`.
- **Concrete invariants & constraints:**
  - Verify zero session-level `SET`, temp tables, or session-scoped advisory locks exist anywhere in the codebase before enabling `NoResetOnClose = true`.
  - Do NOT add `EnableRetryOnFailure()` (breaks all 5 explicit `BeginTransactionAsync` sites).
  - `PatientBooking.Api.csproj` builds clean (`0/0`) and `dotnet list PatientBooking.Api/PatientBooking.Api.csproj package --vulnerable --include-transitive` reports zero vulnerabilities (proving `CentralPackageTransitivePinningEnabled` handles `Microsoft.Bcl.Cryptography`).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api/PatientBooking.Api.csproj -c Release
  dotnet format PatientBooking.Api/PatientBooking.Api.csproj --verify-no-changes
  dotnet list PatientBooking.Api/PatientBooking.Api.csproj package --vulnerable --include-transitive
  ```

### Task 3: EF Core 11 PostgreSQL Configurations, ICU Collation, Shadow `xmin` & Fresh `InitialPostgres` Migration *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`) implementer (builds `Infrastructure` + `Api`, generates `InitialPostgres`, checks `has-pending-model-changes`, dumps `dotnet ef migrations script` to scratch for inspection) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh`, `[cross-agent 3-4/18]`, auditing the generated SQL script, all 8 partial indexes, ICU collation, shadow `xmin`, and `DateTimeOffset` UTC offsets) -> fix loop -> dedicated post-fix `Haiku 5.5` (`low`) re-check (`build`, `format`, `has-pending-model-changes`).
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api.Domain/RefreshToken.cs` (remove `RowVersion` property and its `CA1819` suppression).
  - Edit: `PatientBooking.Api.Application/Features/Auth/RefreshSession/RefreshSessionHandler.cs` (update L72 comment from `RowVersion` to `xmin`).
  - Edit: `PatientBooking.Api.Infrastructure/Persistence/PatientBookingDbContext.cs` (declare `modelBuilder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);`).
  - Edit all SQL-Server-specific configurations under `PatientBooking.Api.Infrastructure/Persistence/Configurations/`:
    - `AdminConfiguration.cs:18` -> `HasFilter("\"AdminNumber\" IS NOT NULL")`
    - `BookingConfiguration.cs:29,36,48` -> `HasFilter("\"DeletedAtUtc\" IS NULL")` and `HasFilter("\"FirstTimeBooking\" AND \"DeletedAtUtc\" IS NULL")`
    - `ClinicConfiguration.cs:14,16` -> `.UseCollation("case_insensitive")` and `HasFilter("\"DeletedAtUtc\" IS NULL")`
    - `EmployeeConfiguration.cs:16` -> `HasFilter("\"EmployeeNumber\" IS NOT NULL")`
    - `PatientConfiguration.cs:25` -> `HasFilter("\"MedicalRecordNumber\" IS NOT NULL")`
    - `RefreshTokenConfiguration.cs:17` -> `builder.Property<uint>("xmin").IsRowVersion();`
    - Inspect `BookingLineItemConfiguration.cs:14` (`decimal(18,2)` maps cleanly to PostgreSQL `numeric(18,2)`).
  - Delete old SQL Server migrations (`PatientBooking.Api.Infrastructure/Persistence/Migrations/*`) via PowerShell `Remove-Item -LiteralPath` (never `rm -rf`) and generate 1 clean baseline migration `InitialPostgres` using local `dotnet tool restore` + `dotnet ef migrations add InitialPostgres --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` (fix leading `_` class name per Lesson 15, ensure LF line endings, ensure `0` analyzer/format issues).
- **Files NOT to touch:** `PatientBooking.Api/Features/**`, `PatientBooking.Api.Tests/**`, `PatientBooking.AppHost/**`, `docker-compose.yml`.
- **Concrete invariants & constraints:**
  - Audit every `DateTimeOffset` write/query across `Domain`, `Application`, and `Infrastructure` to ensure UTC (`Offset == TimeSpan.Zero`) so Npgsql never throws `Cannot write DateTimeOffset with Offset != 0 to timestamp with time zone`.
  - Confirm `BookingPlacement.cs:77` opens a fresh `BeginTransactionAsync` per retry iteration (safe under PostgreSQL `25P02`).
  - `dotnet ef migrations script --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` produces clean PostgreSQL DDL containing `CREATE COLLATION case_insensitive`, all 8 double-quoted partial unique indexes, no `RowVersion` column on `RefreshTokens`, and zero SQL Server syntax (`nvarchar`, `[dbo]`, `rowversion`, `SQL_Latin1`).
  - `dotnet ef migrations has-pending-model-changes` reports no changes.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet tool restore
  dotnet build PatientBooking.Api/PatientBooking.Api.csproj -c Release
  dotnet format PatientBooking.Api/PatientBooking.Api.csproj --verify-no-changes
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  ```

### Task 4: Testcontainers PostgreSQL Migration, Parity Tests & `EXPLAIN (ANALYZE)` Check *(RISK LIST)*
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`) implementer (swaps fixtures + adds parity/`405`/`409` tests; runs build, format, and a targeted test filter on the new parity class) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh`, `[cross-agent 5-6/18]`, verifying no weakened test assertions, true `xmin` concurrency race coverage, `405`/`Allow`, and `40001`/`40P01` `409` coverage) -> fix loop -> dedicated post-fix `Haiku 5.5` (`low`) re-check running the **full `dotnet test PatientBooking.Api.Tests`** suite once on PostgreSQL!
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props` and `PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj` (swap `Testcontainers.MsSql` `4.17.0` for `Testcontainers.PostgreSql` `4.17.0`).
  - Edit: `PatientBooking.Api.Tests/Infrastructure/BookingEndpointTestFixture.cs` (swap `MsSqlContainer` to `PostgreSqlBuilder("postgres:18.7-alpine").Build()`, `.UseNpgsql(...)`, cleanly handle `NpgsqlDataSource` override/disposal without user secrets per Lesson 46).
  - Edit: `PatientBooking.Api.Tests/Infrastructure/MessagingTestFixture.cs` (swap `MsSqlContainer` to `PostgreSqlBuilder("postgres:18.7-alpine").Build()`, remove `PoolBlockingPeriod=NeverBlock`, rename SQL-Server-specific helper methods to database-neutral names such as `StopDatabaseAsync`/`StartDatabaseAsync`/`WaitForDatabaseReadyAsync`).
  - Edit: `PatientBooking.Api.Tests/BookingProjectionTests.cs` (swap `.UseSqlServer(...)` to `.UseNpgsql(...)`).
  - Edit: `PatientBooking.Api.Tests/EmailDeliveryConsumerTests.cs` (replace `SqlException { Number: 2627 or 2601 }` with `PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }`, update database outage helper method names).
  - Delete (retire SQL-Server-only migration test): `PatientBooking.Api.Tests/EmailDeliveryMigrationCompatibilityTests.cs` (using `Remove-Item -LiteralPath`; note exact `-1` delta in Phase 8 results).
  - Create: `PatientBooking.Api.Tests/PostgresParityTests.cs` (covering: (1) trimmed + case-insensitive clinic name uniqueness + `EXPLAIN (ANALYZE)` plan assertion/observation on `ClinicNameQueries`, (2) direct `23505` duplicate clinic name, (3) soft-deleted clinic name reuse, (4) concurrent `xmin` refresh-token rotation -> `409` / single winner, (5) `SentEmailNotifications` `23505` dedup, (6) `FirstTimeBooking` partial unique index + reuse after cancel, (7) `405 Method Not Allowed` returning RFC 9457 `ProblemDetails` AND preserving `Allow` header, (8) `GlobalExceptionHandler` mapping `DbUpdateConcurrencyException`, `40001`, and `40P01` to RFC 9457 `409 Conflict`).
- **Files NOT to touch:** `PatientBooking.Api/Features/**`, `PatientBooking.AppHost/**`, `docker-compose.yml`.
- **Concrete invariants & constraints:**
  - Fix any 7-digit tick (`DateTimeOffset`) precision mismatches cleanly without weakening assertions (PostgreSQL `timestamptz` stores microsecond precision).
  - All remaining baseline tests + all new PostgreSQL parity tests pass on `Testcontainers.PostgreSql` with `APPDATA` pointed at an empty folder (self-contained, Lesson 46).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -c Release
  dotnet format PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj --verify-no-changes
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj
  ```

### Task 5: Aspire `AppHost` & Local/Production Docker Compose Updates *(RISK LIST + APPROVAL GATE)*
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`, loading `aspire-orchestration` and `aspire-monitoring` skills for the Aspire smoke check) implementer (updates `AppHost`, `docker/dev.compose.yaml`, `.env.example`, `docker/.env.dev.example`, drafts the proposed root `docker-compose.yml` diff in scratch/stdout WITHOUT overwriting root `docker-compose.yml` yet, runs `aspire start --non-interactive --isolated` -> `migrator` -> live `/health/ready` + Npgsql OTel span/metric check -> `aspire stop`) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review + **Parallel Dual `xhigh` Panel** (`codex exec` Astra `xhigh` + `agy` Neon `xhigh`, `[cross-agent 7-8/18]`, auditing the proposed root `docker-compose.yml` against every Dokploy/VPS invariant) -> **STOP AND PRESENT THE EXACT ROOT `docker-compose.yml` DIFF TO JP FOR APPROVAL** -> after JP approves, apply the root `docker-compose.yml` edit and run a dedicated post-fix `Haiku 5.5` (`low`) re-check (`docker compose config --quiet`, `docker build`, Production `--migrate` test without `App:PublicBaseUrl`, zero SQL Server references check).
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props` (swap `Aspire.Hosting.SqlServer` `17.0.2` for `Aspire.Hosting.PostgreSQL` `17.0.2`).
  - Edit: `PatientBooking.AppHost/PatientBooking.AppHost.csproj` (swap `Aspire.Hosting.SqlServer` for `Aspire.Hosting.PostgreSQL`; remove dummy `Microsoft.Bcl.Cryptography` `<PackageReference>` now covered by `CentralPackageTransitivePinningEnabled`).
  - Edit: `PatientBooking.AppHost/AppHost.cs` (replace `AddSqlServer` with `AddPostgres("postgres", postgresUser, postgresPassword).WithImageTag("18.7-alpine").WithDataVolume("postgres-data")`, `AddDatabase("PatientBookingDb")`, `WithReference(database, "PatientBookingDbConnectionString")`, `WaitFor(database)`, explicit-start `migrator`, NO `WaitFor(rabbitmq)`).
  - Edit: `docker/dev.compose.yaml` (remove `sqlserver` service and `sqlserver-data` volume; bump `postgres` to `postgres:18.7-alpine` using Task 1's verified `/var/lib/postgresql` mount path and `pg_isready` healthcheck; keep `rabbitmq`, `smtp4dev`, `seq`).
  - Edit: `.env.example` and `docker/.env.dev.example` (replace `MSSQL_SA_PASSWORD` with `POSTGRES_USER` / `POSTGRES_PASSWORD`; zero literal secrets).
  - Edit *(ONLY AFTER JP APPROVES THE DIFF)*: root `docker-compose.yml` (replace `sqlserver` with `postgres:18.7-alpine`, verified `/var/lib/postgresql` mount, `postgres-data`, `pg_isready`, no public `5432`, `${POSTGRES_USER}`/`${POSTGRES_PASSWORD}`, `api` & `migrator` depending on `postgres: condition: service_healthy`; preserve `api-keys:/app/keys`, `rabbitmq: condition: service_started`, `127.0.0.1:15672:15672`, `dokploy-network`, `./Logs:/app/Logs`, `${PUBLIC_BASE_URL}`, manual `migrator` under `profiles: ["tools"]`, and Lesson 59 RabbitMQ hostname caution).
- **Files NOT to touch:** `Dockerfile` (unless `PatientBooking.Benchmarks` needs no change — `Dockerfile` only builds `PatientBooking.Api` and its references), `PatientBooking.Api/Features/**`, `PatientBooking.Api.Tests/**`.
- **Concrete invariants & constraints:**
  - Zero `Aspire.Hosting.Docker` and zero `aspire publish` (ADR 008 Option C).
  - Stop `aspire` cleanly after local smoke so zero processes lock build outputs.
  - Note clearly to JP in the approval gate that dropping the old VPS `sqlserver-data` volume is manual/separate and will NOT be automated.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:ASPIRE_CLI_TELEMETRY_OPTOUT='1'
  aspire start --non-interactive --isolated --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj
  aspire resource migrator start --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --non-interactive
  aspire wait api --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --non-interactive
  aspire stop --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --non-interactive
  $env:POSTGRES_USER='patientbooking'; $env:POSTGRES_PASSWORD='dummy'; $env:JWT_SETTINGS_KEY='dummy'; $env:LOOKUP_PROTECTION_KEY='dummy'; $env:EMAIL_SETTINGS_SMTP_HOST='localhost'; $env:EMAIL_SETTINGS_SMTP_PORT='2525'; $env:EMAIL_SETTINGS_USERNAME='u'; $env:EMAIL_SETTINGS_PASSWORD='p'; $env:GOOGLE_CLIENT_ID='g'; $env:RABBITMQ_USER='u'; $env:RABBITMQ_PASSWORD='p'; $env:PUBLIC_BASE_URL='https://api.example.test'
  docker compose -f docker-compose.yml config --quiet
  docker build -t patientbooking-api:verify .
  ```

### Task 6: Zero-Docker Mechanical Guardrails (`TngTech.ArchUnitNET` + Static SQL Scanner + DFS `.csproj` Check + `CsCheck`)
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "medium"`) implementer (adds `ArchitectureTests.cs` and `DomainPropertyTests.cs`, runs build, format, and filtered zero-Docker tests) -> parallel reviews first: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review (+ single `high` external review `[cross-agent 9/18]` if diff > 150 lines) -> fix loop -> post-fix `Haiku 5.5` (`low`) re-check running the new zero-Docker test classes cleanly.
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props` and `PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj` (add `TngTech.ArchUnitNET` `0.13.5` core package ONLY and `CsCheck` `5.0.2`).
  - Create: `PatientBooking.Api.Tests/ArchitectureTests.cs`:
    - `ArchUnitNET` rules: `Domain` never depends on `Infrastructure`, `Api`, `Npgsql`, `Microsoft.EntityFrameworkCore`, or `Microsoft.AspNetCore.*`; `Application` never depends on `Infrastructure`, `Api`, or `Microsoft.AspNetCore.*`; every `IEndpoint` in `PatientBooking.Api` is `internal sealed` in `PatientBooking.Api.Features.*`; zero `ControllerBase` subclasses; zero Domain entity types exposed as public DTO properties in `Features/*`.
    - Acyclic `.csproj` graph check (DFS over production `<ProjectReference>` XML edges, explicitly skipping `AppHost`'s `ReferenceOutputAssembly="false"` host build reference and asserting nothing references `PatientBooking.Api`).
    - Static SQL boundary scanner over `.cs` files asserting quoted PostgreSQL identifiers and zero rogue unquoted/unknown table references, paired with unit tests verifying the scanner handles `FOR UPDATE` and `ON CONFLICT ... DO UPDATE` cleanly (protecting Phase 9+ `Dapper.AOT` and `NpgsqlBatch` queries).
  - Create: `PatientBooking.Api.Tests/DomainPropertyTests.cs`:
    - `CsCheck` property tests fuzzing `Booking.Create` / `Cancel(now)` cancellation-window boundaries, `Clinic` operating-hours validation, and `RefreshToken.IsActive(now)` sliding vs absolute session caps across arbitrary UTC timestamps.
- **Files NOT to touch:** Production code (`PatientBooking.Api*/**`) unless a real layering bug is uncovered (if so, report `BLOCKED` to main session first).
- **Concrete invariants & constraints:**
  - Zero `NU1605` downgrade warnings (must use core `TngTech.ArchUnitNET` `0.13.5`, NOT `TngTech.ArchUnitNET.xUnitV3`).
  - All new guardrail and property tests run completely without Docker (`< 3 s`).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -c Release
  dotnet format PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj --verify-no-changes
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*ArchitectureTests*"
  dotnet test PatientBooking.Api.Tests/PatientBooking.Api.Tests.csproj -- --filter-class "*DomainPropertyTests*"
  ```

### Task 7: Standalone `PatientBooking.Benchmarks` Baseline (`BenchmarkDotNet 0.15.8`)
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "medium"`) implementer (scaffolds `PatientBooking.Benchmarks`, builds Release `0/0`, runs `--job short` to capture baseline ns/op and B/op) -> inline spec check + fresh `Sonnet 5.5` (`medium`) quality review -> post-fix `Haiku 5.5` (`low`) re-check confirming `dotnet test PatientBooking.App.slnx --list-tests` does NOT run benchmarks and Release build/format pass.
- **Exact files to create or edit:**
  - Edit: `Directory.Packages.props` (pin `BenchmarkDotNet` `0.15.8`), `PatientBooking.App.slnx` (register `PatientBooking.Benchmarks`), and `.editorconfig` (if needed, add a targeted section for `PatientBooking.Benchmarks/*.cs` suppressing `CA1515`/`CA1822` with explicit comments explaining BenchmarkDotNet requires public benchmark classes and instance `[Benchmark]` methods).
  - Create: `PatientBooking.Benchmarks/PatientBooking.Benchmarks.csproj` (inherits `Directory.Build.props`, `<OutputType>Exe</OutputType>`, `<IsTestProject>false</IsTestProject>`, version-less `BenchmarkDotNet` `<PackageReference>`, references `Common`, `Domain`, `Application`, `Infrastructure`).
  - Create: `PatientBooking.Benchmarks/Program.cs` (`BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args)`).
  - Create: `PatientBooking.Benchmarks/HotPathBenchmarks.cs` (`[MemoryDiagnoser]` measuring: (1) reflection `System.Text.Json` DTO serialization & deserialization baseline for Phase 9 comparison, (2) `PersonalDataProtector` encrypt/decrypt, (3) `Booking.Create` / `Cancel` domain path).
- **Files NOT to touch:** `Dockerfile`, `PatientBooking.Api/**`, `PatientBooking.Api.Tests/**`, `.github/workflows/ci-cd.yml`.
- **Concrete invariants & constraints:**
  - Builds cleanly at `0 warnings / 0 errors` under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, `runtime-async=on`.
  - Excluded from `dotnet test PatientBooking.App.slnx` so CI stays fast.
  - Record exact `Mean` (ns/op) and `Allocated` (B/op) numbers in `phase-8.md` results during Task 8.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet run --project PatientBooking.Benchmarks -c Release -- --job short --filter "*"
  ```

### Task 8: ADR `009`, Docs/Rules/Skills Sync & Final Phase 8 Verification Gate
- **Suggested tier:** Main session (`Sonnet 5.5 (medium)` + `Opus Advisor`) drafts ADR `009` and updates docs/rules/skills (or delegates doc edits to a `Sonnet 5.5 (medium)` worker), runs ONE batched synchronous `Haiku 5.5` (`low`) final gate command (redirecting output to scratch files and extracting exact MTP `total`/`failed`/`succeeded` counts, zero SQL Server grep, vulnerability audit, `has-pending-model-changes`, Linux `dotnet/sdk:11.0` container CI check, skills parity, LF check, discard-arm check), runs navigator checks after `get_workspace_status` reports `Reloading: false`, and checks final close-out quality with `Opus Advisor` only if an open risk remains.
- **Exact files to create or edit:**
  - Create: `.claude/knowledge/decisions/009-postgresql18-npgsql-cutover.md` (documents `postgres:18.7-alpine`, PG 18 `/var/lib/postgresql` mount, `NoResetOnClose` + `MaxAutoPrepare`, no `EnableRetryOnFailure()`, shadow `xmin`, ICU `und-u-ks-level2` + `ILike`/regex prohibition, `CentralPackageTransitivePinningEnabled`, `ArchUnitNET` core pin, and `BenchmarkDotNet` baseline).
  - Edit: `AGENTS.md`, `.claude/rules/` (add nondeterministic ICU collation `ILike`/regex rule; update SQL Server references to PostgreSQL 18), `docs/deployment.md`, `.claude/knowledge/aspnet-dokploy-deployment.md`.
  - Edit (both byte-identical copies): `.claude/skills/ef-core/SKILL.md`, `.agents/skills/ef-core/SKILL.md`, `.claude/skills/verify/SKILL.md`, `.agents/skills/verify/SKILL.md`.
  - Edit: `docs/net11-modernization/phase-8.md` (fill `Completed Implementation & Empirical Results` including exact `BenchmarkDotNet` baseline table, `EXPLAIN (ANALYZE)` output, and test delta).
  - Edit: `docs/net11-modernization-handoff.md` (mark Phase 8 `DONE`, update test floor, add new lessons, edit only Phase 8 lines).
- **Files NOT to touch:** `docs/net11-modernization/phase-1.md` through `phase-7.md`, `.claude/settings.local.json`.
- **Concrete invariants & constraints:**
  - Every item in [phase-8.md](phase-8.md) Section 5 (Verification Gate) passes on the final working tree:
    1. `dotnet build PatientBooking.App.slnx -c Release` -> `0 warnings / 0 errors`.
    2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
    3. Zero code/config matches for `SqlServer|SqlClient|SqlException|MsSql|\[DeletedAtUtc\]|SQL_Latin1|PoolBlockingPeriod` (excluding historical docs `phase-1.md`..`phase-7.md` and ADRs `001`..`008`).
    4. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
    5. `dotnet test PatientBooking.App.slnx` -> full Testcontainers PostgreSQL + zero-Docker guardrail/property suite green (`> 144` tests; report exact MTP `total`/`failed`/`succeeded` and duration).
    6. `BenchmarkDotNet` baseline recorded in `phase-8.md`.
    7. Navigator (after `Reloading: false`): `get_endpoint_map` = 39 `minimal-api` routes, 0 unmarked; `detect_antipatterns` = 0 high, 0 `AP009`, medium <= 11; `get_diagnostics` shows only Lesson 22 C# 15 parse artifacts.
    8. Live `/openapi/v1.json` SHA-256 identical to Task 1 baseline (`3.2.0`, 39 ops, zero `/health` paths); live `/health/live` & `/health/ready` `200`; stop `PatientBooking.Api.exe`.
    9. Approved root `docker-compose.yml` passes `docker compose -f docker-compose.yml config --quiet`, `docker build -t patientbooking-api:verify .`, and Production `--migrate` without `App:PublicBaseUrl`; clean Linux `dotnet/sdk:11.0` container restore/format/Release build passes `0/0`; `dotnet list package --vulnerable --include-transitive` reports none; `.claude/skills/` == `.agents/skills/`; 0 discard arms; pure LF everywhere; all Aspire/API processes stopped.
  - End with a ready-to-paste 5-part Phase 9 prompt referencing `AGENTS.md`, `docs/net11-modernization-handoff.md`, and ONLY `docs/net11-modernization/phase-9.md`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  dotnet tool restore
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  docker build -t patientbooking-api:verify .
  ```
