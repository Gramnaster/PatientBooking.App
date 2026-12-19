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
- *Pending Phase 4 execution.*
