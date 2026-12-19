---
name: ef-core
description: >
  EF Core 11 with SQL Server for this repo: PatientBookingDbContext, entity
  configurations, encrypted personal-data columns, filtered unique indexes that
  enforce booking rules, projections, transactions with the email outbox, and the
  manual --migrate workflow with the pinned local dotnet-ef. Use when adding an
  entity, a query, an index, or a migration.
---

# EF Core and SQL Server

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

## Model rules the database enforces

Business invariants live in filtered unique indexes (`Configurations/BookingConfiguration.cs`):

- One active booking per slot: `(ClinicId, AppointmentStartUtc)` unique where `DeletedAtUtc IS NULL`.
- Idempotent create: `(PatientId, IdempotencyKey)` unique.
- First-time surcharge once per clinic: `(PatientId, ClinicId)` unique where
  `FirstTimeBooking = 1 AND DeletedAtUtc IS NULL`.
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
- EF Core 11 adds `MaxByAsync`/`MinByAsync` and SQL Server full-text (`FreeTextTable`,
  `ContainsTable`) and vector search (experimental, `EF9105`). None are used here yet.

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
- `RefreshToken.RowVersion` is a `[Timestamp]` concurrency token; handle
  `DbUpdateConcurrencyException` as a conflict.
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
- EF Core 11 defaults `UseSqlServer` to compatibility level 160; check generated SQL if a
  deployed server is older.

Hand schema design, query tuning, and migration review to the `ef-core-specialist` subagent.
