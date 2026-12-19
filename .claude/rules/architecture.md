# Architecture Rules

`AGENTS.md` (Architecture) is the source of truth for this project's layout and phase plan. These
rules apply it; where a generic kit default differs, this file and `AGENTS.md` win.

## Presentation

- **Today: MVC controllers.** `[ApiController]` + attribute routing under `PatientBooking.Api/Controllers/`, each action one service call translated by `BaseApiController.ToActionResult`. Add routes as controller actions until Phase 5.
- **Phase 5 target: Minimal APIs.** One `IEndpoint` per feature in its own file, discovered by `app.MapEndpoints()`, returning `TypedResults`. `Program.cs` never lists routes inline or calls per-feature `Map*Endpoints()` methods.
- **No partial migration.** Do not add single Minimal API endpoints beside the controllers before Phase 5; mixed styles make the cutover harder to verify.
- **Route stability.** Paths and casing (`/api/Booking/...`) stay byte-identical through the cutover; a changed path needs JP's approval.

## Layers and dependencies

- **Dependency direction is inward.** Domain depends on nothing it does not own. Application depends on Domain. Infrastructure depends on Application and Domain. Presentation composes everything.
- **Infrastructure owns the adapters.** `PatientBooking.Api.Infrastructure` holds `PatientBookingDbContext`, entity configurations, migrations, the Data Protection converters, Identity services, RabbitMQ, MailKit, and Google token validation. Application reaches them only through its ports in `Abstractions/` (`IPatientBookingDbContext`, `IPasswordSignInChecker`, `IGoogleTokenValidator`, `IAccountEmailSender`). `ICurrentUser` is the one port the Api project implements (`HttpContextCurrentUser`).
- **Boundaries are enforced by project references.** If two layers must not couple, they have no reference. Run `get_project_graph` before adding a project or reference.
- **Vertical slices (Phase 4, done).** Each use case is a folder `Features/<Area>/<UseCase>/` holding its request DTO, validator, and one `public sealed <UseCase>Handler` with `HandleAsync(..., CancellationToken)`. Code shared by two or more slices of an area goes in `Features/<Area>/Common/` (not `Shared`, which CA1716 rejects). Register each new handler in `ApplicationModule.AddApplication()`; controllers take it as a `[FromServices]` action parameter. Never reintroduce a per-area service class or interface.

## Data access

- **No repository pattern over EF Core.** Slice handlers inject `IPatientBookingDbContext` (DbSets, `Database`, `ChangeTracker`, `SaveChangesAsync`); Infrastructure, the Api project, and the tests use `PatientBookingDbContext`. The context is already the unit of work and repository, and a wrapper hides change tracking, batching, and compiled queries.

## Shared kernel

- **`PatientBooking.Api.Common` holds contracts only:** config models, enums, and the `Outcome`/`AppError` result types (C# 15 `union` and `closed` record, Phase 3). Business logic belongs in Domain or Application.
- **Entities own their rules (Phase 3).** `Booking.Create`/`Cancel`, `RefreshToken.Issue`/`IsActive`/`Revoke`, `EmailOutboxMessage.MarkDispatched`/`RecordDispatchFailure`/`MarkExpired`, and `Clinic.Create`/`UpdateDetails`/`SoftDelete`/`ReplaceOperatingHours` are the only writers of the state they guard (`private set`). Creation-only fields are `init`, so EF Core and test seeds still use object initializers.

## Choosing or changing architecture

- Use the `architecture-advisor` skill and the `dotnet-architect` subagent for structural decisions, and record the decision in `.claude/knowledge/decisions/`.
