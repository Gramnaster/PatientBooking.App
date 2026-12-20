# Phase 8 - PostgreSQL 18.7 Cutover, Mechanical Guardrails & Benchmark Baseline

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons (`1` to `60`).
Execution task plan: [phase-8-tasks.md](phase-8-tasks.md).

## 1. Context & Settled Decisions
- **Pure production API parity:** Swap SQL Server 2022 to `postgres:18.7-alpine` with zero HTTP route, status code, ProblemDetails, or OpenAPI `3.2.0` changes on the 39 existing routes (beyond giving routing `405 Method Not Allowed` responses uniform RFC 9457 `ProblemDetails` while keeping the `Allow` header, and mapping database concurrency/serialization/deadlock exceptions to `409 Conflict` instead of `500`).
- **Install guardrails and benchmark baseline *before* Phases 9 to 13:** Adding zero-Docker architecture tests (`TngTech.ArchUnitNET`, static SQL boundary scanner, DFS acyclic `.csproj` check), property-based tests (`CsCheck`), and a standalone `BenchmarkDotNet` project here touches zero production contracts while protecting every subsequent phase against layering drift, rogue SQL, edge-case bugs, and blind optimizations.
- **Why `postgres:18.7-alpine` (`measured` 2026-12-19):** Live probe confirmed full ICU collation (`und-u-ks-level2`), `btree_gist`, and PostgreSQL 18.4+'s nondeterministic unique-index fix at ~250 MB smaller than Debian (> 2 GB smaller than SQL Server 2022).
- **PostgreSQL 18 volume layout (`PGDATA`):** Official `postgres:18` images mount the persistent volume at `/var/lib/postgresql` (storing versioned data under `/var/lib/postgresql/18/docker`), not `/var/lib/postgresql/data`. Verify the image's `VOLUME` and `PGDATA` via `docker inspect postgres:18.7-alpine` before finalizing `docker-compose.yml` and `docker/dev.compose.yaml`.
- **Option C orchestration & deploy split (ADR 008 section 7):** `PatientBooking.AppHost/AppHost.cs` handles local Aspire 17 runs only (`aspire start` / `aspire run`, plain `Microsoft.NET.Sdk`, `AddDotnetProject`, explicit-start `migrator`); there is no `Aspire.Hosting.Docker` or `aspire publish` step. Root `docker-compose.yml` stays hand-written as the single Dokploy deploy source, and `docker/dev.compose.yaml` stays as the `dotnet watch` + Seq fallback.
- **Fresh baseline migration (`InitialPostgres`):** Replace the 20 SQL Server migrations with 1 PostgreSQL baseline migration, preserving manual `--migrate` mode. Dropping the VPS `sqlserver-data` volume still requires JP's explicit approval.
- **No `EnableRetryOnFailure()`:** Keep `UseNpgsql(dataSource)` without `EnableRetryOnFailure()` (matching [InfrastructureModule.cs](../../PatientBooking.Api.Infrastructure/InfrastructureModule.cs)). All 5 explicit `BeginTransactionAsync` sites (`Register`, `BookingPlacement`, `CreateEmployee`, `DeleteEmployee`, `AdminBootstrapper`) would throw `InvalidOperationException`, and retrying non-idempotent `UserManager` calls weakens correctness. Record in ADR `009`.
- **Shadow `xmin` concurrency token:** Replace `byte[] RowVersion` on [RefreshToken.cs](../../PatientBooking.Api.Domain/RefreshToken.cs) with `builder.Property<uint>("xmin").IsRowVersion()` in [RefreshTokenConfiguration.cs](../../PatientBooking.Api.Infrastructure/Persistence/Configurations/RefreshTokenConfiguration.cs). Removes the physical column and the `CA1819` suppression.

## 2. Target Metrics
- **Database image:** `postgres:18.7-alpine` across `PatientBooking.AppHost`, root `docker-compose.yml`, `docker/dev.compose.yaml`, and `Testcontainers.PostgreSql`.
- **Packages (verified live on NuGet 2026-12-19):**
  - Remove: `Microsoft.EntityFrameworkCore.SqlServer`, `Microsoft.Data.SqlClient`, `OpenTelemetry.Instrumentation.SqlClient`, `Testcontainers.MsSql`, `Aspire.Hosting.SqlServer`.
  - Add:
    - `Npgsql.EntityFrameworkCore.PostgreSQL` (`11.0.0`), `Npgsql.OpenTelemetry` (`11.0.0`)
    - `Testcontainers.PostgreSql` (`4.17.0`), `Aspire.Hosting.PostgreSQL` (`17.0.2`)
    - `TngTech.ArchUnitNET` (`0.13.5`, core package only: avoids `TngTech.ArchUnitNET.xUnitV3`'s stale `xunit.v3.assert 1.1.0` pin against `xunit.v3 4.0.4`, `measured`)
    - `CsCheck` (`5.0.2`, native `net11.0`, 0 dependencies, `measured`)
    - `BenchmarkDotNet` (`0.15.8`) in standalone `PatientBooking.Benchmarks` console project (registered in `PatientBooking.App.slnx`, excluded from `dotnet test` so CI stays fast)
- **Migrations:** 20 SQL Server migrations -> **1** PostgreSQL baseline (`InitialPostgres`).
- **SQL Server leftovers:** **0** code/config references (`SqlServer`, `SqlClient`, `SqlException`, `MsSql`, `SQL_Latin1`, `[DeletedAtUtc]`, `PoolBlockingPeriod`).
- **OpenAPI `3.2.0`:** Byte-identical SHA-256 to Phase 7 baseline (39 operations, 0 unmarked).
- **Test floor:** `144` baseline tests (minus retired SQL-Server-only `EmailDeliveryMigrationCompatibilityTests`, plus PostgreSQL parity, `405`/`409` error mapping, `ArchUnitNET`, static SQL/DFS scanners, and `CsCheck` tests -> strictly `> 144` green).

## 3. Code Sites Audited (`measured`, 2026-12-19)
1. **Provider & OTel:** [InfrastructureModule.cs](../../PatientBooking.Api.Infrastructure/InfrastructureModule.cs) (L44), [ServiceDefaultsExtensions.cs](../../PatientBooking.ServiceDefaults/ServiceDefaultsExtensions.cs) (L70), [AppHost.cs](../../PatientBooking.AppHost/AppHost.cs) (L18-22).
2. **Bracket-quoted index filters (8 sites):** `AdminConfiguration.cs:18`, `EmployeeConfiguration.cs:16`, `PatientConfiguration.cs:25`, `ClinicConfiguration.cs:16`, `BookingConfiguration.cs:29,36,48`.
3. **Case-insensitive clinic names & decimals:** `ClinicConfiguration.cs:14` (`SQL_Latin1_General_CP1_CI_AS`) and `ClinicNameQueries.cs:19` (`btrim` verified live on `postgres:18.7-alpine`; inspect `EXPLAIN (ANALYZE)` for index usage). `BookingLineItemConfiguration.cs:14` (`decimal(18,2)` maps cleanly to PostgreSQL `numeric(18,2)`).
4. **Concurrency token & duplicate-key / exception sites:** `RefreshToken.cs:36-37`, `RefreshSessionHandler.cs:72` (comment), `RefreshTokenConfiguration.cs:17`, `EmailDeliveryConsumer.cs:2,161`, [GlobalExceptionHandler.cs](../../PatientBooking.Api/Handlers/GlobalExceptionHandler.cs), [Problems.cs](../../PatientBooking.Api/Errors/Problems.cs) (already handles `401`/`403`/`404`/`415`; add `405`).
5. **Explicit transaction retry safety (`25P02`):** `BookingPlacement.cs:77` opens a fresh `BeginTransactionAsync` per retry iteration, so PostgreSQL's aborted-transaction state is cleanly rolled back on `continue;` without poisoning the next attempt.
6. **Timestamps & fixtures:** Zero `DateTime` properties in Domain (`measured`); audit `DateTimeOffset.Offset == TimeSpan.Zero` and 6-digit microsecond precision. Swap `MessagingTestFixture.cs`, `BookingEndpointTestFixture.cs`, `BookingProjectionTests.cs`, `EmailDeliveryConsumerTests.cs`; retire `EmailDeliveryMigrationCompatibilityTests.cs`.
7. **NU1903 transitive pin cleanup:** Enable `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` in `Directory.Packages.props` so a single `<PackageVersion Include="Microsoft.Bcl.Cryptography" Version="11.0.1" />` pins transitive dependencies solution-wide without dummy `<PackageReference>` lines in `Application`, `Infrastructure`, or `AppHost` (verify `dotnet list package --vulnerable --include-transitive` reports 0 vulnerabilities).

## 4. Planned Changes

1. **Packages, Npgsql Provider, Error Mapping & `ServiceDefaults` Telemetry:**
   - Update `Directory.Packages.props` (enabling `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` and keeping `Microsoft.Bcl.Cryptography 11.0.1` pinned centrally) and remove dummy `Microsoft.Bcl.Cryptography` `<PackageReference>` lines from `Application`, `Infrastructure`, and `AppHost` (verify restore and vulnerability audit).
   - Configure `NpgsqlDataSourceBuilder` (`services.AddSingleton(dataSource)` so DI disposes it cleanly, and `AddDbContext<PatientBookingDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()))`) with automatic statement preparation (`MaxAutoPrepare = 128`, `AutoPrepareMinUsages = 2`, `MaxPoolSize = 64`) and `NoResetOnClose = true` (after verifying zero session-level `SET` statements, temp tables, or session-scoped locks leak out of requests, removing ~1.5 `DISCARD ALL` round trips per pooled connection open). Preserve explicit connection-string overrides when tests supply them.
   - Update [GlobalExceptionHandler.cs](../../PatientBooking.Api/Handlers/GlobalExceptionHandler.cs) to map `DbUpdateConcurrencyException` and PostgreSQL `40001` (`SerializationFailure`) / `40P01` (`DeadlockDetected`) centrally to RFC 9457 `409 Conflict` `ProblemDetails` (with stable `extensions.code`) instead of leaking `500`.
   - Extend [Problems.cs](../../PatientBooking.Api/Errors/Problems.cs) `WriteEmptyStatusProblemAsync` to include `StatusCodes.Status405MethodNotAllowed` alongside `401`/`403`/`404`/`415`, preserving the `Allow` header and verifying zero regression on existing route tests.
   - Update [ServiceDefaultsExtensions.cs](../../PatientBooking.ServiceDefaults/ServiceDefaultsExtensions.cs) using exact verified `Npgsql.OpenTelemetry 11.0.0` methods (`measured`):
     - `WithTracing(t => ... .AddNpgsql())` (removing `AddSqlClientInstrumentation()`)
     - `WithMetrics(m => ... .AddNpgsqlInstrumentation())`

2. **EF Configurations, ICU Collation & Shadow `xmin`:**
   - Rewrite all 8 `HasFilter(...)` predicates with double-quoted PostgreSQL identifiers (`"\"DeletedAtUtc\" IS NULL"`, `"\"FirstTimeBooking\" AND \"DeletedAtUtc\" IS NULL"`, etc.).
   - Add `builder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);` in `PatientBookingDbContext.OnModelCreating` and `.UseCollation("case_insensitive")` on `Clinic.Name`. Document the `EF.Functions.ILike` / regex prohibition on nondeterministic columns in `.claude/rules/`.
   - Switch `RefreshToken` to shadow `uint xmin` (`IsRowVersion()`) and remove `RowVersion`, its `CA1819` suppression, and stale comments (`RefreshSessionHandler.cs:72`).

3. **Duplicate-Key Classification & `DateTimeOffset` Audit:**
   - Update `EmailDeliveryConsumer.cs:161` to `PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }` (`23505`).
   - Verify every `DateTimeOffset` write/query uses UTC (`Offset == TimeSpan.Zero`) and fix any 7-digit tick comparisons in tests.

4. **Fresh Baseline Migration (`InitialPostgres`), Aspire `AppHost` & Hand-Written Compose Updates (Approval Gate):**
   - Replace `Migrations/*` with `dotnet ef migrations add InitialPostgres --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` (fix leading `_` class name per Lesson 15) and inspect `dotnet ef migrations script`.
   - Update `PatientBooking.AppHost/AppHost.cs` to `AddPostgres("postgres", postgresUser, postgresPassword).WithImageTag("18.7-alpine").WithDataVolume("postgres-data")`, `AddDatabase("PatientBookingDb")`, `api` waiting for `database` (and NOT waiting for `rabbitmq`), and explicit-start `migrator`.
   - Update `docker/dev.compose.yaml` (remove `sqlserver`, bump `postgres` to `postgres:18.7-alpine` with verified PG 18 volume mount) and `.env.example` / `docker/.env.dev.example` (`POSTGRES_USER` / `POSTGRES_PASSWORD`).
   - Prepare the exact hand-written diff for root `docker-compose.yml` replacing `sqlserver` with `postgres:18.7-alpine` (verified `/var/lib/postgresql` mount, `pg_isready` healthcheck, no public `5432`, `postgres-data`, `${POSTGRES_PASSWORD}`, preserving `api-keys:/app/keys` mode 700, `rabbitmq` `service_started` + Lesson 59 hostname caution, `dokploy-network`, `127.0.0.1:15672:15672`, `./Logs:/app/Logs`, `${PUBLIC_BASE_URL}`, manual `migrator` under `profiles: ["tools"]`, zero literal secrets) and **stop for JP's approval** before overwriting root `docker-compose.yml`.

5. **PostgreSQL Parity Tests, Mechanical Guardrails & Benchmark Baseline:**
   - Swap Testcontainers fixtures to `PostgreSqlBuilder("postgres:18.7-alpine")`, remove `PoolBlockingPeriod=NeverBlock`, rename SQL Server helper methods to database-neutral names, retire `EmailDeliveryMigrationCompatibilityTests`, and add PostgreSQL parity tests: trimmed/case-insensitive clinic names + `EXPLAIN (ANALYZE)` verification, direct `23505`, soft-delete name reuse, concurrent `xmin` refresh-token rotation, `SentEmailNotifications` `23505`, `FirstTimeBooking` partial index + reuse, `405 Method Not Allowed` RFC 9457 body + `Allow` header, and `40001`/`40P01`/`DbUpdateConcurrencyException` -> `409 Conflict`.
   - **Zero-Docker `ArchitectureTests` (`TngTech.ArchUnitNET 0.13.5` + static scanners):**
     - `Domain` never depends on `Infrastructure`, `Api`, `Npgsql`, `Microsoft.EntityFrameworkCore`, or `Microsoft.AspNetCore.*`.
     - `Application` never depends on `Infrastructure`, `Api`, or `Microsoft.AspNetCore.*`.
     - Every `IEndpoint` implementation in `PatientBooking.Api` is `internal sealed` and resides in `PatientBooking.Api.Features.*`.
     - No legacy MVC `ControllerBase` subclasses exist.
     - Zero public `Outcome` / `AppError` DTO leaks of Domain entities from `Features/*`.
     - **Acyclic `.csproj` graph check (DFS):** verifies production `<ProjectReference>` edges stay strictly acyclic and nothing references `PatientBooking.Api` (ignoring `AppHost`'s `ReferenceOutputAssembly="false"` host build edge explicitly).
     - **Static SQL boundary scanner:** regex-scans raw SQL string literals across `.cs` files to assert explicit schema/table quoting and zero rogue table references (with unit tests guarding the regex against `FOR UPDATE` and `ON CONFLICT ... DO UPDATE`, protecting Phase 9+ `Dapper.AOT` and `NpgsqlBatch` queries).
   - **Zero-Docker `DomainPropertyTests` (`CsCheck 5.0.2`):**
     - Randomized fuzz properties over `Booking.Create` / `Cancel(now)` cancellation-window boundaries, `Clinic` operating-hours validation, and `RefreshToken.IsActive(now)` sliding vs absolute session caps across arbitrary UTC timestamps.
   - **Standalone `PatientBooking.Benchmarks` (`BenchmarkDotNet 0.15.8`):**
     - Add console project (`PatientBooking.Benchmarks`, registered in `PatientBooking.App.slnx`, excluded from `dotnet test`) with `[MemoryDiagnoser]` measuring Phase 8 baselines: reflection `System.Text.Json` DTO serialization/deserialization, `PersonalDataProtector` encrypt/decrypt, and `Booking.Create` / `Cancel` domain paths. Record baseline ns/op and B/op in `phase-8.md` results for Phase 9 and Phase 10 before/after comparisons.

6. **Docs, Rules, Synced Skills & ADR `009`:**
   - Write `.claude/knowledge/decisions/009-postgresql18-npgsql-cutover.md` and update `AGENTS.md`, `.claude/rules/`, `docs/deployment.md`, `.claude/knowledge/aspnet-dokploy-deployment.md`, and synced `.claude/skills/` <-> `.agents/skills/` (`ef-core`, `verify`).

## 5. Verification Gate (Phase 8)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. Zero code/config matches for `SqlServer|SqlClient|SqlException|MsSql|\[DeletedAtUtc\]|SQL_Latin1|PoolBlockingPeriod`.
4. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
5. `dotnet test PatientBooking.App.slnx` -> all parity, `ArchUnitNET`, static SQL/DFS, and `CsCheck` tests green on `Testcontainers.PostgreSql` (report exact MTP `total`/`failed`/`succeeded` counts and retired migration test delta).
6. `dotnet run --project PatientBooking.Benchmarks -c Release -- --job short` -> baseline ns/op and allocated bytes recorded.
7. `/openapi/v1.json` SHA-256 identical to Phase 7 baseline (`3.2.0`, 39 ops); live `/health/live` & `/health/ready` `200`; stop `PatientBooking.Api.exe`.
8. Aspire local smoke (`aspire start --non-interactive --isolated`): Postgres `18.7-alpine`, RabbitMQ, smtp4dev, explicit-start `migrator`, API healthy with correlated Npgsql traces + metrics; `aspire stop` cleanly afterward.
9. Approved root `docker-compose.yml` passes `docker compose -f docker-compose.yml config --quiet`, `docker build -t patientbooking-api:verify .`, and Production `--migrate` without `App:PublicBaseUrl`; clean Linux `dotnet/sdk:11.0` container restore/format/Release build passes 0/0; 0 vulnerable packages; 0 discard arms; `.claude/skills/` == `.agents/skills/`; pure LF everywhere.

---

## Completed Implementation & Empirical Results (filled at Phase 8 close-out)
Closed 2026-12-20, committed on `master` (a98f6b4..0de1337). Decision record: [ADR 009](../../.claude/knowledge/decisions/009-postgresql18-npgsql-cutover.md).

### What shipped

- **Cutover.** `postgres:18.7-alpine`, Npgsql 11.0.0, a single `NpgsqlDataSource` singleton (`NoResetOnClose`, `MaxAutoPrepare=128`, `AutoPrepareMinUsages=2`, `MaxPoolSize=64`, `CommandTimeout(30)`), no `EnableRetryOnFailure()`, shadow `xmin` on `RefreshToken`, ICU `case_insensitive` on `Clinic.Name`, 7 partial unique indexes, and one `InitialPostgres` migration in place of the 20 SQL Server migrations.
- **409 mapping.** `DbUpdateConcurrencyException` and PG `40001`/`40P01` return `database.concurrency-conflict` (EventId 3202). `Problems.WriteEmptyStatusProblemAsync` also covers 405. `RefreshTokenRevoker.RevokeAllActiveAsync` is set-based.
- **Hosting.** AppHost `AddPostgres(...).WithImageTag("18.7-alpine").WithDataVolume("postgres-data")` with `PatientBookingDb`; root `docker-compose.yml` and `docker/dev.compose.yaml` rewritten for PostgreSQL.
- **Guardrails.** `ArchitectureTests` (ArchUnitNET 0.13.5 core, 42 tests) and `DomainPropertyTests` (CsCheck 5.0.2, 10 tests), both zero-Docker. `PostgresParityTests` adds 19 Testcontainers tests.
- **Benchmarks.** `PatientBooking.Benchmarks` on BenchmarkDotNet 0.15.8.
- **Docs.** `AGENTS.md`, `.claude/rules/*`, the `ef-core`, `verify`, and `aspnet-testing` skills in both `.claude/skills/` and `.agents/skills/` (parity confirmed), `docs/deployment.md`, the Dokploy knowledge file, ADR 009, and the handoff.

### Test delta

Baseline 144. Retired `EmailDeliveryMigrationCompatibilityTests` (-1), added 19 `PostgresParityTests` (162), then 42 `ArchitectureTests` and 10 `DomainPropertyTests`. Measured total 214, failed 0, succeeded 214, skipped 0, duration 3m 30s 876ms.

### EXPLAIN evidence

`PostgresParityTests.ExplainAnalyze_ClinicNameTrimPredicate_RunsAsFilterWhilePlainEqualityUsesIndex` runs `EXPLAIN (ANALYZE, COSTS OFF)` inside a transaction with `SET LOCAL enable_seqscan = off`. The `btrim(c."Name") = btrim($1)` predicate (the `ClinicNameQueries` form) appears only as a `Filter:` line, never as an `Index Cond:`. Plain `c."Name" = $1` uses `IX_Clinics_Name` with an `Index Cond`. The plans go to the xUnit output helper, so the raw plan text was not captured in the repo.

### Benchmark baseline (Task 7 implementer run)

BenchmarkDotNet 0.15.8, `--job short`, in-process because 0.15.8 does not recognise `net11.0` (`Program.cs` appends `--inProcess`). Error and StdDev are large; treat this as a rough Phase 9 baseline.

| Method | Mean | Error | StdDev | Gen0 | Allocated |
|---|---:|---:|---:|---:|---:|
| JsonSerialize | 693.87 ns | 472.63 ns | 25.906 ns | 0.0610 | 984 B |
| JsonDeserialize | 1,348.94 ns | 377.53 ns | 20.694 ns | 0.0820 | 1304 B |
| PersonalDataProtect | 2,946.69 ns | 789.55 ns | 43.278 ns | 0.0267 | 464 B |
| PersonalDataUnprotect | 2,521.44 ns | 2,187.59 ns | 119.909 ns | 0.0153 | 272 B |
| BookingCreate | 44.98 ns | 151.28 ns | 8.292 ns | 0.0326 | 512 B |
| BookingCancel (includes a Create) | 57.55 ns | 150.75 ns | 8.263 ns | 0.0326 | 512 B |

### Deviations from the plan

- The spec said 8 filtered indexes. The old snapshot's 9 filters were 7 app indexes plus 2 automatic Identity filters, so the spec's 8 was a miscount.
- BenchmarkDotNet needs `--inProcess` on `net11.0`.
- `POSTGRES_DB: PatientBookingDb` added to the root compose so the database exists with exact casing on first boot.
- `RefreshTokenRevoker` became set-based (`ExecuteUpdateAsync`) because MVCC readers do not block under an `xmin` token.
- Dev compose uses the `postgres18-data` volume and binds the port to `127.0.0.1`.
- The compose healthcheck uses `-h 127.0.0.1` because the init-time temporary server is socket-only.
- The `Microsoft.Bcl.Cryptography` 11.0.1 pin stays (removing it causes NU1903).
- The layering rule exempts exactly the `Microsoft.AspNetCore.Identity` namespace (it lives in Microsoft.Extensions.Identity assemblies).
- The ArchUnit DTO rule is stricter than the spec.

### Deferred items

1. `Clinic.Name` trailing-space uniqueness gap. Decision for JP: trim in `Clinic.Create`/`UpdateDetails` plus a data migration.
2. `AdminBootstrapper` Serializable transaction can throw `40001` at startup with 2 or more instances.
3. `BookingPlacement.cs:76`: a concurrent request with the same idempotency key returns SlotUnavailable (predates the port).
4. `RefreshToken.cs:15` `[MaxLength(450)]` is a SQL Server leftover.
5. `DateTimeOffset.MaxValue` loses sub-microsecond precision (harmless).
6. Policy question for JP: should the revoke-all race winner's new token survive? The set-based revoker revokes everything active at execution time.
7. Npgsql metrics were not verified at runtime in the Aspire smoke (Aspire CLI 17.0.2 has no `otel metrics` command); traces were.
8. A `WRN` about `ApplicationUserConfiguration` having no parameterless constructor appears in api and migrator logs (origin unchecked).
9. Gitignored `.env` and `docker/.env.dev` still hold `MSSQL_*` variables; JP replaces them.
10. BenchmarkDotNet 0.16.0-preview.2 may recognise `net11.0` natively; revisit in Phase 9.

### Verification gate results

| # | Gate item | Result |
|---|---|---|
| 1 | Release build, 0 warnings / 0 errors | `measured`: 0 / 0 |
| 2 | `dotnet format --verify-no-changes` | `measured`: exit 0 |
| 3 | Zero SQL Server pattern matches in code and config | `measured`: 0 code/config hits; remaining hits are historical docs only |
| 4 | `has-pending-model-changes` | `measured`: no changes (run with an env-var connection string because a stale SQL Server value sits in the local user-secrets) |
| 5 | `dotnet test` (total/failed/succeeded) | `measured`: 214 / 0 / 214, 3m 30s 876ms |
| 6 | Benchmarks baseline | Recorded above (Task 7 run); not re-run at the gate |
| 7 | OpenAPI SHA-256, health probes | `measured`: 3.2.0, 0 `/health` paths, hash identical to the Task 1 baseline once the embedded `servers` URL (host and port of the run) is normalized; `/health/live` and `/health/ready` both 200; endpoint map 39 routes, 0 unmarked; antipatterns 0 high, 11 medium (all AP005) |
| 8 | Aspire local smoke | `measured`: AppHost started, migrator exit 0, api/postgres/rabbitmq healthy, Npgsql `postgresql` trace spans seen, `aspire stop` clean; Npgsql metrics not verified (CLI has no metrics command) |
| 9 | Compose config, Docker build, Production `--migrate`, clean-container build, vulnerable packages, discard arms, skills parity, LF | `measured`: compose config rc 0, `docker build` rc 0, Production `--migrate` without `App:PublicBaseUrl` rc 0 (1 history row), clean `dotnet/sdk:11.0` restore/format/Release build 0 warnings / 0 errors, 0 vulnerable packages, no discard arm over `AppError`/`Outcome`, `.claude/skills` identical to `.agents/skills`, 0 CR bytes |
