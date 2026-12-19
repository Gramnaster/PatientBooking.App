# Phase 4 - Vertical Slices Reorganization (Application Layer)

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- God-services eliminated: `UsersService.cs` (**983 lines**, 10 constructor dependencies with `#pragma warning disable S107`) and `BookingServices.cs` (**474 lines**) decomposed into single-purpose Vertical Slice handlers (`Features/<Area>/<UseCase>/`).
- Feature locality: every use case colocates its Request/Response records, Validator, and Handler inside one feature folder (no scattering across `Contracts/`, `Services/`, `DTOs/`, `Validators/`, `Mappers/`).
- DI composition: `ApplicationModule.AddApplication(this IServiceCollection)` registers all slice handlers cleanly (no MediatR, no reflection-heavy service locator).
- Build & Tests: **0 warnings / 0 errors**, **all existing + Phase 3 tests passing**.

## Root Causes Observed
1. **Horizontal layer scatter across `PatientBooking.Api.Application`:**
   - Changing a single booking or auth flow requires touching 5+ folders (`Contracts/`, `Services/`, `DTOs/<Area>/`, `Validators/<Area>/`, `Mappers/`).
   - `UsersService.cs:26-39` requires `#pragma warning disable S107` because one class handles registration, login, email confirmation, resend, password reset, refresh tokens, session listing/revocation, TOTP 2FA setup/enable/disable/login, Google external login, and soft/permanent account deletion.
   - `BookingServices.cs` handles both patient self-service booking flows and clinic-staff booking flows in one 474-line class.

## Planned Changes
1. **Reorganize `PatientBooking.Api.Application` into Feature Slices:**
   - Create `Features/` with four clean vertical areas, colocating Request/Response DTOs, FluentValidation validators, and focused handler classes per slice (plus small shared internal helpers per area where genuinely reused, e.g., JWT token issuance in `Features/Auth/Shared/TokenIssuer.cs` and outbox email composition in `Features/Auth/Shared/` and `Features/Bookings/Shared/`):
     - `Features/Bookings/`: `GetMyBookings`, `GetBooking`, `CreateBooking`, `CancelBooking`, `GetClinicBookings`, `GetClinicBooking`, `CreateClinicBooking`, `CancelClinicBooking`, plus `Shared/BookingProjections.cs` (preserving explicit `.Select(...)` projections for encrypted PII columns!).
     - `Features/Clinics/`: `ListClinics`, `GetClinic`, `CreateClinic`, `UpdateClinic`, `DeleteClinic`, `GetOperatingHours`, `UpdateOperatingHours`.
     - `Features/Employees/`: `ListEmployees`, `GetEmployee`, `CreateEmployee`, `UpdateEmployee`, `DeleteEmployee`.
     - `Features/Auth/`: `Register`, `Login`, `ConfirmEmail`, `ResendConfirmation`, `ForgotPassword`, `ResetPassword`, `RefreshSession`, `Logout`, `ListSessions`, `RevokeSession`, `TwoFactorSetup`, `TwoFactorEnable`, `TwoFactorDisable`, `TwoFactorLogin`, `ExternalLogin`, `DeleteAccount`, `DeleteUser`.
2. **Introduce `ApplicationModule` and remove dead ceremony:**
   - Add `ApplicationModule.AddApplication(this IServiceCollection)` registering slice handlers (directly or via `IHandler` marker assembly scan, no MediatR) and FluentValidation validators.
   - Remove the 1-to-1 `IBookingService` / `IClinicService` / `IEmployeeService` / `IUsersService` god-interfaces and old horizontal `Services/`, `Contracts/` (keeping only real external abstractions in `Abstractions/`), `DTOs/`, `Validators/`, `Mappers/` folders once every slice is migrated.
   - Remove `#pragma warning disable S107` (each slice handler now takes only the 2 to 4 dependencies it actually uses!).
3. **Transitional Controller Delegation:**
   - Update the 5 existing controllers to inject and call the new slice handlers directly (thin 3-line actions) so Phase 4 finishes with a green build and green 24+ test suite before Phase 5 removes MVC Controllers altogether.
   - Preserve `BookingProjectionTests` (retargeting it to the new `GetClinicBooking` slice / `BookingProjections` without weakening assertions).

## Verification Gate (Phase 4)
- Build: `dotnet build PatientBooking.App.slnx` passes with **0 warnings / 0 errors**.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests (Docker Desktop running): Full `PatientBooking.Api.Tests` suite passes unmodified (all 24 baseline integration tests + Phase 3 domain unit tests).
- Roslyn MCP: `get_endpoint_map` = **39 endpoints (`0` unmarked)**, `detect_antipatterns` = **0 high-confidence findings**, zero `#pragma warning disable S107` remaining in `Application`.

---

## Completed Implementation & Empirical Results (filled at Phase 4 close-out)

Done 2026-12-19, committed on `master` as `60bd61c..566a8c1`.

### What changed
- **God-services removed:** `UsersService.cs` (941 lines at removal, not the 983 planned), `BookingServices.cs` (419), `ClinicServices.cs` (183), `EmployeeService.cs` (188), and `IUsersService`/`IBookingService`/`IClinicService`/`IEmployeeService`. The one `#pragma warning disable S107` in Application went with `UsersService`; the largest handler constructor now has 6 parameters (`ExternalLoginHandler`, `RefreshSessionHandler`).
- **37 slice handlers**, each a `public sealed <UseCase>Handler` with `HandleAsync(..., CancellationToken)` (the two delete slices expose `SoftDeleteAsync`/`HardDeleteAsync`):
  - `Features/Auth/` (17): Register, Login, ConfirmEmail, ResendConfirmation, ForgotPassword, ResetPassword, RefreshSession, Logout, ListSessions, RevokeSession, TwoFactorSetup, TwoFactorEnable, TwoFactorDisable, TwoFactorLogin, ExternalLogin, DeleteAccount, DeleteUser.
  - `Features/Bookings/` (8): GetMyBookings, GetBooking, CreateBooking, CancelBooking, GetClinicBookings, GetClinicBooking, CreateClinicBooking, CancelClinicBooking.
  - `Features/Clinics/` (7): ListClinics, GetClinic, CreateClinic, UpdateClinic, DeleteClinic, GetOperatingHours, UpdateOperatingHours.
  - `Features/Employees/` (5): ListEmployees, GetEmployee, CreateEmployee, UpdateEmployee, DeleteEmployee.
- **Per-area shared code in `Features/<Area>/Common/`** (not `Shared/` as planned: CA1716 rejects the VB keyword, handoff lesson 28):
  - Auth: `TokenIssuer` (access, 2FA-pending, and refresh tokens; token pair + login notification), `RefreshTokenRevoker`, `RefreshTokenSecrets`, `AccountDeletion` (soft/hard delete, last-admin guard), `ConfirmationLinkBuilder`, `AuthLoggerExtensions`, and the shared DTOs `LoginResponseDto`, `RefreshTokenRequestDto`, `TwoFactorCodeDto`.
  - Bookings: `BookingPlacement` (idempotency, slot validation, booking-number retry, confirmation outbox row in one transaction), `CurrentPatientLookup`, `BookingProjections` (the explicit `.Select(...)` PII projection, renamed from `BookingMapper`), `GetBookingDto`, `GetBookingLineItemDto`.
  - Clinics: `ClinicMapper`, `ClinicNameQueries`, `GetClinicDto`. Employees: `EmployeeMapper`, `GetEmployeeDto`.
- **Request DTOs and validators moved into their slice** with unchanged type names, so OpenAPI schema ids did not move.
- **Ports consolidated in `Abstractions/`:** `Abstractions/Email` (`IAccountEmailSender`, `ILoginNotificationSender`, `IEmailTransportSender`), `Abstractions/Messaging` (`IEmailEventPublisher`), `Abstractions/Identity` (`IBreachedPasswordChecker` joins the existing ports). `IdentifierCodeEncoder` moved to `Identifiers/` because `AdminBootstrapper` in Infrastructure uses it too. `Contracts/`, `Services/`, `DTOs/`, `Validators/`, `Mappers/`, and `Extensions/` no longer exist. `Messaging/` and `Errors/` stay.
- **`ApplicationModule.AddApplication()`** registers the 37 handlers and 6 helpers as scoped, explicitly (no MediatR, no scan), plus `AddValidatorsFromAssemblyContaining(typeof(ApplicationModule))`. `FluentValidation.DependencyInjectionExtensions` moved from Api to Application at the same 12.2.0 pin. `Program.cs` calls `builder.Services.AddApplication()`.
- **Controllers:** `AuthController`, `ClinicController`, `ClinicBookingController`, and `EmployeesController` take their handler as a `[FromServices]` action parameter and have no constructor. `BookingController` takes its 4 handlers through the constructor, because its `<see cref>` XML docs render action signatures into the OpenAPI document (handoff lesson 29). The 7 `AuthController` actions without a `CancellationToken` gained one.
- **`BookingProjectionTests`** now builds `GetClinicBookingHandler` directly. It was renamed `HandleAsync_EncryptedPatientNames_ReturnsDecryptedFullName` and its assertions are unchanged. Its `NoRequestCurrentUser` stub went too, since the handler does not take `ICurrentUser`.
- **Behavior kept as-is**, including plain login returning an access token only (no refresh token, no login notification), the `"unknown"`/`"Unknown"` IP fallbacks, idempotent logout, and the CA1508 pragma on the external-login union switch. Two deliberate deltas: the last-admin `AnyAsync` checks now receive the request's `CancellationToken`, and log categories are the handler types instead of `UsersService` (EventIds unchanged).

### Verification (2026-12-19)
| Gate | Result |
|:--|:--|
| `dotnet build PatientBooking.App.slnx` | **0 warnings / 0 errors** (`measured`) |
| `dotnet format PatientBooking.App.slnx --verify-no-changes` | exit **0** (`measured`) |
| `dotnet test PatientBooking.App.slnx` | baseline before edits 64/64 (1m 44s); after refactor **64/64** (1m 49s); final run after the `BookingController` change in the row below **64/64**, 0 failed, 0 skipped (1m 46s) (`measured`) |
| `get_endpoint_map` | **39** routes, **0** unmarked (`measured`) |
| `detect_antipatterns` | **0** high; **11** medium (all AP005 catch sites, was 18 with 7 AP009 in `AuthController`) (`measured`) |
| `get_diagnostics` | 210 errors, all C# 15 `union`/`closed` parse artifacts (`Outcome`/`AppError` unresolved, lesson 22), 0 warnings (`measured`) |
| `dotnet ef migrations has-pending-model-changes` | "No changes have been made to the model since the last migration." (`measured`) |
| `/openapi/v1.json` before vs after | byte-identical, same SHA-256 (`measured`) |
| `#pragma warning disable S107` in Application | **0** (`measured`, grep) |
| New discard `_ =>` arms | **0**; the only `_ =>` in touched files is the existing rate-limiter factory lambda in `Program.cs` (`measured`, grep) |
| Line endings of modified and new files | all LF (`measured`, `git ls-files --eol` + `grep -l $'\r'`) |

### Docs and rules updated
`AGENTS.md` (Application layout, slice conventions, data access), `.claude/rules/architecture.md` (vertical-slices rule, data access), the `aspnet-auth`, `ef-core`, and `minimal-api` skill path tables (mirrored to `.agents/skills/`), `.claude/knowledge/rabbitmq-email-delivery.md` (class names and source paths, including pre-existing stale Infrastructure and migration paths), `docs/deployment.md` (one sentence), and stale comments in `RefreshToken.cs`, `BookingConfiguration.cs`, `EmailOutboxDispatcher.cs`, `EmailEnvelope.cs`, and three test headers.

### Left for later
- Example outputs in the `checkpoint`, `wrap-up`, `verify`, and `workflow-mastery` skills still cite `BookingServices.cs` as sample text. They are illustrations, not layout rules, so they were left alone.
- Phase 5 replaces the controllers with one `IEndpoint` per slice. Each endpoint can inject its handler directly, so the `[FromServices]` parameters and `BookingController`'s constructor go away with the controllers.
