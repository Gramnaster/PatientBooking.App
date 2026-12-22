---
name: ef-core
description: >
  EF Core 11 with PostgreSQL 18 (Npgsql) for this repo: PatientBookingDbContext, entity
  configurations, encrypted personal-data columns, partial unique indexes that
  enforce booking rules, projections, transactions with the email outbox, xmin
  concurrency, and the manual --migrate workflow with the pinned local dotnet-ef.
  Use when adding an entity, a query, an index, or a migration.
---

# EF Core and PostgreSQL

## Layout

| Piece | Location |
|---|---|
| `PatientBookingDbContext` (Identity store included) | `PatientBooking.Api.Infrastructure/Persistence/PatientBookingDbContext.cs` |
| `IEntityTypeConfiguration<T>` classes | `PatientBooking.Api.Infrastructure/Persistence/Configurations/` |
| Migrations | `PatientBooking.Api.Infrastructure/Persistence/Migrations/` (all analyzers off there, per `.editorconfig`) |
| Encryption converters | `PatientBooking.Api.Infrastructure/Security/` (`PersonalDataProtector`, `LookupProtector`) |
| Application's view of the context | `PatientBooking.Api.Application/Abstractions/Persistence/IPatientBookingDbContext.cs` |
| Queries and writes | `PatientBooking.Api.Application/Features/<Area>/<UseCase>/*Handler.cs`, through `IPatientBookingDbContext` |

A new `DbSet` that Application queries goes on both `PatientBookingDbContext` and
`IPatientBookingDbContext`. `PersonalDataProtector`'s Data Protection purpose is a pinned literal
that still names the old `Domain.Security` namespace; never change it, or stored PII becomes unreadable.

The connection string `ConnectionStrings:PatientBookingDbConnectionString` comes from
`dotnet user-secrets` locally and environment variables on the server, never `appsettings*.json`.
One `NpgsqlDataSource` singleton (`InfrastructureModule.CreateDataSource`) feeds the context. It sets
`NoResetOnClose=true`, `MaxAutoPrepare=128`, `AutoPrepareMinUsages=2`, `MaxPoolSize=64` only when the
connection string leaves them unset. `CommandTimeout(30)` is explicit. Never add
`EnableRetryOnFailure()`: the retrying strategy rejects the explicit `BeginTransactionAsync` sites.
Decision record: ADR 009.

## Model rules the database enforces

Business invariants live in partial unique indexes and check constraints
(`Configurations/BookingConfiguration.cs`) and one exclusion constraint, with double-quoted identifiers
in the filter SQL:

- No overlapping active bookings at a clinic: `EX_Bookings_ClinicId_AppointmentPeriod`, a GiST exclusion
  on `(ClinicId =, AppointmentPeriod &&)` where `"DeletedAtUtc" IS NULL AND "Status" <> 'NoShow'`. EF
  cannot model it, so it exists only in migration SQL (`btree_gist`). `AppointmentPeriod` is a generated
  `tstzrange`. A violation is `23P01`; check for an idempotent replay before reporting it (ADR 013).
- Idempotent create: `(PatientId, IdempotencyKey)` unique.
- First-time surcharge once per clinic: `(PatientId, ClinicId)` unique where
  `"FirstTimeBooking" AND "DeletedAtUtc" IS NULL`.
- Readable numbers (`BookingNumber`, `MedicalRecordNumber`, `EmployeeNumber`, `AdminNumber`) are
  unique; services retry on the `DbUpdateException` a race produces (see `CreateBookingBodyAsync`).

Keep these in the database. An application-side check alone loses the race.

## Encrypted personal data

`ApplicationUserConfiguration` puts `ValueConverter`s on `UserName`, `Email`, `PhoneNumber`,
`FirstName`, and `LastName` (`PersonalDataProtector`), and an HMAC `LookupProtector` on `NormalizedEmail`/`NormalizedUserName`
so they stay queryable by equality.

- Query encrypted columns only by equality on the lookup-protected values.
- Project encrypted properties with an explicit `.Select(...)`; Mapperly cannot safely project
  converter-backed columns in every shape (`BookingProjectionTests` guards this).
- Column length is fixed by `ProtectedColumnMaxLength`; ciphertext is longer than plaintext.

## Collation and time types

- `Clinic.Name` uses the nondeterministic ICU collation `case_insensitive` (`und-u-ks-level2`).
  Use equality and ordering only. `LIKE`, `ILike`, and regex fail on it. It does not pad trailing
  spaces like SQL Server, so `"X"` and `"X "` both pass the unique index; `ClinicNameQueries.cs`
  pre-checks.
- `CREATE COLLATION` needs CREATE on schema public, so the migrator login must own the database.
- `timestamptz` and `time` keep microseconds. Npgsql 11 writes only offset 0, and
  `DateTimeOffset.MaxValue` stores as `infinity`.

## Reads

```csharp
List<GetBookingDto> bookings = await db.Bookings
    .AsNoTracking()
    .Where(b => b.PatientId == patientId && b.DeletedAtUtc == null)
    .OrderByDescending(b => b.AppointmentStartUtc)
    .ProjectToGetBookingDto()              // explicit Select in BookingMapper
    .ToListAsync(ct);
```

- Scope by the caller in the query (`PatientId == current patient`), so another patient's row is
  simply absent and the endpoint returns 404.
- Two sibling collections in one `Include` chain multiply rows; use `AsSplitQuery()`. EF Core 11
  prunes unneeded to-one joins in split queries for you.
- Lazy loading stays off.
- EF Core 11 adds `MaxByAsync`/`MinByAsync` and vector search (experimental, `EF9105`). None are
  used here yet.

## Writes, transactions, and the outbox

```csharp
await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
await db.SaveChangesAsync(ct);                 // business rows
db.EmailOutboxMessages.Add(outboxMessage);     // same transaction
await db.SaveChangesAsync(ct);
await tx.CommitAsync(ct);
```

- A business write and its `EmailOutboxMessage` commit together; the dispatcher publishes later.
- `ExecuteUpdateAsync`/`ExecuteDeleteAsync` skip the change tracker; write any related rows
  explicitly in the same transaction.
- `RefreshToken` carries a shadow `xmin` row version. `DbUpdateConcurrencyException` and PG
  40001/40P01 map to 409 `database.concurrency-conflict`. PG MVCC readers do not block on a row
  lock, so concurrent tracked read-modify-save throws; use set-based `ExecuteUpdateAsync` where
  that is wrong (`RefreshTokenRevoker`). Any error aborts the whole transaction (25P02).
- Collection navigations are get-only (`ICollection<T> X { get; } = []`); add to them, never
  reassign.

## Migrations (manual, never at startup)

```sh
dotnet tool restore                                   # pinned dotnet-ef 11.x
dotnet ef migrations add <Name> --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
```

- Apply with the app's migrate mode (`dotnet run --project PatientBooking.Api -- --migrate`), which runs
  `MigrateAsync` and exits. Never call `Database.Migrate()` during normal startup. Deployed
  databases follow `docs/deployment.md`.
- EF Core 11's `dotnet ef database update <Name> --add` creates and applies in one step. Do not use
  it here: every migration must be read before it is applied.
- Read every generated migration. Anything that drops a column, table, or data needs JP's
  approval of the exact SQL first (`dotnet ef migrations script`).
- Build after adding a migration; generated code still compiles under warnings-as-errors.
- The migration history starts at `InitialPostgres`, followed by `AddIdentityPasskeys` and
  `AddBookingLifecycleAndRangeExclusion`; the 20 SQL Server migrations are gone.

Hand schema design, query tuning, and migration review to the `ef-core-specialist` subagent.
