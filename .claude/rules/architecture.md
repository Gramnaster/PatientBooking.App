---
paths:
  - "**/*.cs"
  - "**/*.csproj"
  - "PatientBooking.App.slnx"
description: >
  Layers, slices, hosting and data-access invariants.
---

# Architecture

`AGENTS.md` (Architecture) is the source of truth for layout.

- Minimal APIs: one `IEndpoint` per feature, no inline routes in `Program.cs`, no MVC. Role and
  clinic checks are authorization policies. Route paths and casing are stable; changing one needs
  JP's approval.
- Application reaches Infrastructure only through ports in `Abstractions/`; host-coupled ports
  (`ICurrentUser`, `IClinicCacheInvalidator`, `IClinicOperationsNotifier`,
  `IUserConnectionRevoker`) are implemented by the Api. Check `get_project_graph` before adding
  a reference.
- Slices live in `Features/<Area>/<UseCase>/`, shared code in that area's `Common/`. Register each
  handler in `ApplicationModule.AddApplication()`. No per-area services.
- `PatientBooking.Api.Common` holds contracts only. Entities alone write the state their rules
  guard (`private set`).
- ServiceDefaults references no layer and adds no default resilience handler, because the HIBP
  client carries its own. AppHost is local only; Dokploy deploys the hand-written root
  `docker-compose.yml` (ADR 008). AppHost references the Api with
  `ReferenceOutputAssembly="false"`, so `get_project_graph` shows no edge.

## Data

- No repository over EF Core. A new `DbSet` goes on both `PatientBookingDbContext` and
  `IPatientBookingDbContext`.
- One `NpgsqlDataSource` (`InfrastructureModule.CreateDataSource`) sets `NoResetOnClose`,
  `MaxAutoPrepare=128`, `AutoPrepareMinUsages=2` and `MaxPoolSize=64` only when the connection
  string leaves them unset. Never `EnableRetryOnFailure()` (ADR 009).
- Read encrypted `ApplicationUser` columns through an explicit `.Select`; Mapperly cannot safely
  project value-converted columns.
- Booking invariants stay in database constraints, because an app-side check loses the race.
  Overlap is prevented by the GiST exclusion `EX_Bookings_ClinicId_AppointmentPeriod`, which
  exists only in migration SQL (`btree_gist`). On violation `23P01`, check for an idempotent
  replay before reporting it (ADR 013).
- `RefreshToken` has a shadow `xmin`. Concurrency errors (`40001`, `40P01`) map to 409
  `database.concurrency-conflict`. Concurrent tracked read-modify-write throws; use
  `ExecuteUpdateAsync` where losing is harmless. Any error aborts the transaction (`25P02`).
- `ExecuteUpdate`/`ExecuteDelete` skip the change tracker. A business write and its outbox row
  share one transaction.
- `Clinic.Name` has a nondeterministic ICU collation: equality and ordering only. It does not
  pad trailing spaces, so `ClinicNameQueries` pre-checks the trimmed name.
- `timestamptz` takes offset 0 only and keeps microseconds.
- Read every generated migration; dropping data needs JP's approval of the exact SQL. Never
  `database update --add`.

Record structural decisions in `docs/decisions/`.
