---
paths:
  - "**/*.cs"
  - "**/*.csproj"
  - "PatientBooking.App.slnx"
description: >
  Layer boundaries, vertical slices, and project layout rules that apply
  AGENTS.md (Architecture) when moving code between projects.
---

# Architecture Rules

`AGENTS.md` (Architecture) is the source of truth for this project's layout and phase plan. These
rules apply it; where a generic kit default differs, this file and `AGENTS.md` win.

## Presentation

- **Minimal APIs (Phase 5, done).** One `internal sealed <UseCase>Endpoint : IEndpoint` per feature under `PatientBooking.Api/Features/<Area>/`, discovered by `MapEndpoints()` (reflection, sorted by full name) inside `ApiModule.MapApi()`. Each maps a full literal route with `.WithName`, `.WithSummary`, `.WithTags`, and explicit `.RequireAuthorization(...)` or `.AllowAnonymous()`, and its static `HandleAsync` takes the slice handler plus `CancellationToken` and returns `OutcomeResults.ToOk`/`ToNoContent`. `Program.cs` never lists routes inline or calls per-feature `Map*Endpoints()` methods.
- **No MVC.** There are no controllers, `AddControllers()`, or MVC filters. Cross-cutting request work is a group-level endpoint filter factory in `PatientBooking.Api/Filters/` (`BindingFailureFilterFactory`, `RequestValidationFilterFactory`), and role or clinic checks are authorization policies (`AuthorizationPolicies.AdminOrEmployee`).
- **Role checks need `IAuthorizeData`.** Use `.RequireAuthorization()`, `.RequireAuthorization(new AuthorizeAttribute { Roles = "..." })`, or a named policy. The policy-builder lambda overload adds no `IAuthorizeData`, so `BearerSecurityRequirementOperationTransformer` would drop the Bearer requirement from OpenAPI.
- **Route stability.** Paths and casing (`/api/Booking/...`) stay byte-identical; a changed path needs JP's approval.

## Layers and dependencies

- **Dependency direction is inward.** Domain depends on nothing it does not own. Application depends on Domain. Infrastructure depends on Application and Domain. Presentation composes everything.
- **Infrastructure owns the adapters.** `PatientBooking.Api.Infrastructure` holds `PatientBookingDbContext`, entity configurations, migrations, the Data Protection converters, Identity services, RabbitMQ, MailKit, and Google token validation. Application reaches them only through its ports in `Abstractions/` (`IPatientBookingDbContext`, `IPasswordSignInChecker`, `IGoogleTokenValidator`, `IAccountEmailSender`). `ICurrentUser` is the one port the Api project implements (`HttpContextCurrentUser`).
- **Boundaries are enforced by project references.** If two layers must not couple, they have no reference. Run `get_project_graph` before adding a project or reference.
- **Vertical slices (Phase 4, done).** Each use case is a folder `Features/<Area>/<UseCase>/` holding its request DTO, validator, and one `public sealed <UseCase>Handler` with `HandleAsync(..., CancellationToken)`. Code shared by two or more slices of an area goes in `Features/<Area>/Common/` (not `Shared`, which CA1716 rejects). Register each new handler in `ApplicationModule.AddApplication()`; its `IEndpoint` takes it as a `HandleAsync` parameter resolved from DI. Never reintroduce a per-area service class or interface.

## Hosting projects (Phase 7)

- **`PatientBooking.ServiceDefaults`** holds `AddServiceDefaults()` (OpenTelemetry, service discovery, the `ready` health-check collection) and `MapDefaultEndpoints()` (`/health/live`, `/health/ready` with `.ShortCircuit()` and `.AllowAnonymous()`). The Api is its only consumer, it references no layer project, and it adds no default resilience handler because the HIBP client carries its own.
- **`PatientBooking.AppHost`** is local orchestration only (`aspire start`). It references the Api with `ReferenceOutputAssembly="false"` (so navigator's `get_project_graph` shows no edge for it) and is not copied into the Dockerfile. It never generates deploy files: Dokploy deploys the hand-written root `docker-compose.yml` (ADR 008).
- **Both use the plain `Microsoft.NET.Sdk`** with central package versions. `Aspire.AppHost.Sdk` is obsolete in Aspire 17 and fails the build with ASPIRE012.

## Data access

- **No repository pattern over EF Core.** Slice handlers inject `IPatientBookingDbContext` (DbSets, `Database`, `ChangeTracker`, `SaveChangesAsync`); Infrastructure, the Api project, and the tests use `PatientBookingDbContext`. The context is already the unit of work and repository, and a wrapper hides change tracking, batching, and compiled queries.
- **One `NpgsqlDataSource`.** `InfrastructureModule.CreateDataSource` builds a DI singleton from configuration and applies `NoResetOnClose`, `MaxAutoPrepare=128`, `AutoPrepareMinUsages=2`, and `MaxPoolSize=64` only when the connection string leaves the key unset. Never add `EnableRetryOnFailure()` (5 explicit `BeginTransactionAsync` sites).
- **Optimistic concurrency is shadow `xmin`.** `RefreshToken` carries it. `DbUpdateConcurrencyException` and PostgreSQL `40001`/`40P01` map to 409 `database.concurrency-conflict`. PostgreSQL readers do not block on a row lock, so a concurrent tracked read-modify-write throws; use a set-based `ExecuteUpdateAsync` where losing is harmless (`RefreshTokenRevoker`). Any error aborts the whole transaction (`25P02`).
- **Nondeterministic ICU collation on `Clinic.Name`** (`case_insensitive`, `und-u-ks-level2`). PostgreSQL does not support `LIKE`, `ILike`, or regex on such a column, so use equality and ordering only. The collation does not pad trailing spaces like SQL Server, so `ClinicNameQueries` pre-checks the trimmed name.
- **Write `DateTimeOffset` with offset 0.** Npgsql 11 rejects other offsets for `timestamptz`, which stores microseconds.

## Shared kernel

- **`PatientBooking.Api.Common` holds contracts only:** config models, enums, and the `Outcome`/`AppError` result types (C# 15 `union` and `closed` record, Phase 3). Business logic belongs in Domain or Application.
- **Entities own their rules (Phase 3).** `Booking.Create`/`Cancel`, `RefreshToken.Issue`/`IsActive`/`Revoke`, `EmailOutboxMessage.MarkDispatched`/`RecordDispatchFailure`/`MarkExpired`, and `Clinic.Create`/`UpdateDetails`/`SoftDelete`/`ReplaceOperatingHours` are the only writers of the state they guard (`private set`). Creation-only fields are `init`, so EF Core and test seeds still use object initializers.

## Choosing or changing architecture

- Use the `architecture-advisor` skill and the `dotnet-architect` subagent for structural decisions, and record the decision in `docs/decisions/`.
