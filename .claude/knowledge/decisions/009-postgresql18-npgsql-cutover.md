# ADR-009: PostgreSQL 18 and Npgsql 11 Cutover

## Status

Accepted (Phase 8 of the .NET 11 modernization, 2026-12-20). Supersedes the SQL Server choice recorded in the
original stack. The cutover has not been run on the VPS yet.

## Context

The API ran on SQL Server through EF Core 11. Phase 8 moves it to PostgreSQL 18 so local, test, and deployed
environments share a smaller image, a free license, and an engine the project wants to measure with
`EXPLAIN (ANALYZE)`. The move also needed guardrails that hold the new rules mechanically, and a benchmark baseline
for Phase 9. Each choice below records what was measured, not assumed.

## Decision

### 1. Image and volume

`postgres:18.7-alpine` everywhere (root `docker-compose.yml`, `docker/dev.compose.yaml`, the AppHost via
`WithImageTag("18.7-alpine")`). PG18 images mount `/var/lib/postgresql` and keep PGDATA at
`/var/lib/postgresql/18/docker`. Mounting `/var/lib/postgresql/data` makes the image refuse to start. In the
AppHost, `WithImageTag` must come before `WithDataVolume`. The dev compose volume is `postgres18-data` because an
older PG17 `postgres-data` volume holds an incompatible cluster.

### 2. Data source and pooling

One `NpgsqlDataSource` singleton is built in `InfrastructureModule.CreateDataSource`. It applies
`NoResetOnClose=true`, `MaxAutoPrepare=128`, `AutoPrepareMinUsages=2`, and `MaxPoolSize=64` only when the
connection string leaves the key unset. `CommandTimeout(30)` stays explicit.

### 3. No `EnableRetryOnFailure()`

The retrying execution strategy rejects user-initiated transactions, and the repository has 5 explicit
`BeginTransactionAsync` sites (register, booking placement, create and delete employee, admin bootstrap). Retries stay at the call sites
that need them.

### 4. Concurrency

`RefreshToken` carries a shadow `xmin` row version. `DbUpdateConcurrencyException` and PG `40001`/`40P01` map to
409 with code `database.concurrency-conflict` (EventId 3202). `Problems.WriteEmptyStatusProblemAsync` also covers 405.
PG MVCC readers do not block on a row lock, so two tracked read-modify-save calls under an `xmin` token throw
instead of queueing. `RefreshTokenRevoker.RevokeAllActiveAsync` is therefore set-based (`ExecuteUpdateAsync`).
PG aborts the whole transaction on any statement error (`25P02`), so handlers cannot swallow a failure and keep
writing. The `EmailDeliveryConsumer` duplicate-key check is `PostgresException { SqlState: UniqueViolation }`.

### 5. Collation and indexes

`Clinic.Name` uses the ICU nondeterministic collation `case_insensitive` (`und-u-ks-level2`). Nondeterministic
collations reject `LIKE`, `ILike`, and regex, so the rule is equality and ordering only. The collation does not
reproduce SQL Server's trailing-space padding: the unique index accepts `"X"` and `"X "`, and only the
app-level pre-check in `ClinicNameQueries.cs` guards it. `CREATE COLLATION` needs CREATE on schema `public`, so
the migrator login must own the database.

Seven partial unique indexes carry double-quoted identifiers in their filters. The old snapshot's 9 filters were
these 7 plus 2 automatic Identity filters; the spec's "8" was a miscount. A fresh `InitialPostgres` migration
replaced the 20 SQL Server migrations.

### 6. Types

`timestamptz` and PG `time` have microsecond precision. Npgsql 11 requires offset 0 on writes, and
`DateTimeOffset.MaxValue` stores as `infinity`.

### 7. Packages

Npgsql 11.0.0, `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0, `Npgsql.OpenTelemetry` 11.0.0,
`Aspire.Hosting.PostgreSQL` 17.0.2, `Testcontainers.PostgreSql` 4.17.0, `CsCheck` 5.0.2, `BenchmarkDotNet` 0.15.8, and
`TngTech.ArchUnitNET` 0.13.5. ArchUnitNET stays on the core package, not `.xUnitV3`, so the tests keep plain
`Assert`. `CentralPackageTransitivePinningEnabled=true` lifts transitive versions to the central pins. The
`Microsoft.Bcl.Cryptography` 11.0.1 pin stays: removing it brings back NU1903.

### 8. Mechanical guardrails

`ArchitectureTests` (layering, `IEndpoint` shape, no `ControllerBase`, DTOs not exposing Domain types, an acyclic `.csproj` project graph via DFS, and `StaticSqlScanner` for double-quoted PascalCase PostgreSQL identifiers) and `DomainPropertyTests` (CsCheck) need no Docker. Exhaustive switches stay compiler-enforced (CS8509) and discard arms are checked by `/verify`.
ArchUnitNET `Types()` excludes referenced assemblies, so a rule about an external type needs a positive control
that proves it can fail. The layering rule bans `Microsoft.AspNetCore.*` in inner layers except the
`Microsoft.AspNetCore.Identity` namespace, which ships in the Microsoft.Extensions.Identity assemblies.

### 9. Benchmark baseline

`PatientBooking.Benchmarks` runs BenchmarkDotNet 0.15.8 with `--job short`, in-process, because 0.15.8 does not
recognise `net11.0` (`Program.cs` appends `--inProcess`). Error and StdDev are large, so the numbers are a rough
Phase 9 baseline, not a regression gate.

### 10. Deployment

The root compose requires `POSTGRES_USER` and `POSTGRES_PASSWORD` (`${VAR:?...}`), sets `POSTGRES_DB:
PatientBookingDb`, and exposes no host port. The healthcheck is `pg_isready -h 127.0.0.1`, because the image's
first-start temporary server listens on the socket only. `api` and `migrator` wait on `service_healthy`. Passwords
must be alphanumeric or hex because they sit in a plain connection string. The new `postgres-data` volume starts
empty, nothing migrates from SQL Server, and `migrator` runs once before `api` serves traffic. The old
`sqlserver-data` volume stays until JP drops it by hand.

## Consequences

### Positive

- One engine and one image tag across AppHost, dev compose, tests, and deploy.
- Business invariants stay in partial unique indexes and an `xmin` token, so races fail in the database.
- Layering, DTO, acyclic project-graph, and quoted-SQL rules are tests, not review habits.
- A recorded benchmark baseline exists for Phase 9.

### Negative

- Nothing migrates from SQL Server. The VPS starts empty and the admin seed may need re-provisioning.
- `Clinic.Name` cannot use `LIKE`, `ILike`, or regex, and trailing-space uniqueness has a gap.
- Retries on transient failures are manual because the retrying strategy is off.
- The benchmark numbers carry wide error bars.

### Mitigations

- `PostgresParityTests` (19 tests) cover collation, indexes, `xmin`, time types, and an `EXPLAIN` check that the
  `btrim` clinic-name predicate runs as a filter while plain equality uses `IX_Clinics_Name`.
- `docs/deployment.md` has the first-deploy and cutover steps; the Dokploy knowledge file has the compose facts.
- Deferred items sit in `docs/net11-modernization-handoff.md` (trailing-space uniqueness, 40001 on multi-instance
  admin bootstrap, concurrent idempotency-key response, the stale `[MaxLength(450)]` on `RefreshToken`, revoke-all
  race policy, Npgsql metrics not verified at runtime, BenchmarkDotNet 0.16 preview).
