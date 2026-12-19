# Phase 3 - Rich Domain Invariants & C# 15 Unions

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- String-keyed error switching (`ErrorCodes` enum + `nameof(...)` + `_ => 500` runtime fallback in `BaseApiController.cs`): **eliminated**, replaced by compiler-exhaustiveness-checked C# 15 `union` / `closed` outcome types.
- Anemic domain mutations in `BookingServices.cs` / `ClinicServices.cs` / `UsersService.cs`: core domain invariants moved onto `Booking`, `Clinic`, `RefreshToken`, and `EmailOutboxMessage` entity methods.
- Build & Tests: **0 warnings / 0 errors**, **>= 24 / 24 tests passing**.

## Root Causes Observed
1. **String-keyed `Result` / `ResultError` (`PatientBooking.Api.Common/Results/Result.cs`, `BaseApiController.cs:35-55`):**
   - `Result` stores `ResultError[]` with free-form string `Code`, forcing `BaseApiController.MapErrorsToResponse` to match on `nameof(ErrorCodes.*)` with a `_ => 500` catch-all that hides unmapped failure cases until runtime.
   - `ErrorCodes` lacks stable domain error keys (`bookings.cancellation-window-closed`, `bookings.slot-unavailable`, `auth.account-unavailable`) recommended by the `error-handling` skill.
2. **Anemic domain entities (`PatientBooking.Api.Domain/Booking.cs`, `Clinic.cs`, `RefreshToken.cs`):**
   - `Booking` has public setters for every property; `BookingServices.cs:102-125` directly enforces the 6-hour cancellation rule (`MinimumCancellationNotice`) and mutates `DeletedAtUtc`/`UpdatedAtUtc` on `Booking` and every `BookingLineItem`.
   - No C# 14 `field` keyword, `extension(...)` blocks, or C# 15 `union` / `closed` / `with(...)` features are used anywhere yet.

## Planned Changes
1. **C# 15 `union` / `closed` Error & Outcome Contracts:**
   - Probe C# 15 `union` and `closed` syntax with SDK `11.0.101` + analyzers (`SonarAnalyzer`, `Meziantou`, `Roslynator`) in a tiny scratch check first to catch any analyzer false positives early and document any needed `.editorconfig` rule adjustments with rationale.
   - Design a clean `closed` error hierarchy in `PatientBooking.Api.Common` (or `Domain/Common`), e.g.:
     - `public closed record AppError(string Code, string Detail);`
     - Sealed subtypes: `NotFoundError`, `ConflictError`, `ValidationError` (with field dictionary), `UnprocessableError`, `ForbiddenError`, `UnauthorizedError`, `BadRequestError`.
   - Pair with a C# 15 generic outcome union (`public union Outcome<T>(Success<T>, AppError);` and `public union Outcome(Success, AppError);`, or `closed record Outcome<T>` if shared members/methods like `IsSuccess` read cleaner after the probe). Ensure every `switch` over `AppError` or `Outcome<T>` is **compiler-verified exhaustive with zero discard `_` arm**.
   - Introduce stable `<module>.<reason>` error codes (e.g., `bookings.not-found`, `bookings.cancellation-too-late`, `bookings.slot-taken`, `auth.invalid-credentials`) exposed in RFC 9457 `ProblemDetails.Extensions["code"]` without breaking existing HTTP status codes or tests.
2. **Rich Domain Behavior on Entities:**
   - Move business invariants onto entity methods while keeping EF Core materialization clean (private/protected parameterless constructors where needed):
     - `Booking.Create(...)` (calculates standard vs first-time line items, stamps timestamps) and `Booking.Cancel(DateTimeOffset now)` (enforces 6-hour cutoff, rejects already-cancelled, soft-deletes booking + all `LineItems` atomically, returns C# 15 `Outcome`).
     - `RefreshToken.Revoke(DateTimeOffset now)` and `IsActive(DateTimeOffset now)` (plus absolute session expiry check).
     - `EmailOutboxMessage.MarkDispatched(DateTimeOffset now)` / `MarkExpired(DateTimeOffset now)` / `IsExpired(DateTimeOffset now)`.
     - `Clinic.UpdateDetails(...)` and `ClinicOperatingHours` validation invariants.
   - Adopt C# 14 `field` keyword (property normalization/trimming), `extension(...)` blocks (e.g., `ClaimsPrincipal` / `IQueryable` helpers), and C# 15 collection expression arguments (`[with(StringComparer.OrdinalIgnoreCase), ...]`) where they simplify real code.
3. **Update Callers & Unit Tests for Domain Rules:**
   - Update Application services and `BaseApiController` to consume the new C# 15 `Outcome` / `AppError` exhaustively (no `_ => 500` branch for known errors).
   - Add fast, zero-Docker unit tests in `PatientBooking.Api.Tests` covering `Booking.Cancel`, `Booking.Create`, `RefreshToken` expiry/revocation, and exhaustive `AppError` mapping.

## Verification Gate (Phase 3)
- Build: `dotnet build PatientBooking.App.slnx` passes with **0 warnings / 0 errors**.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests: Full `PatientBooking.Api.Tests` suite passes (**24 baseline + new domain unit tests**).
- Code check: Zero references to legacy `ErrorCodes` string enum switching remain; `AppError` mapping switch is exhaustiveness-checked without a discard arm.

---

## Completed Implementation & Empirical Results (filled at Phase 3 close-out)
- *Pending Phase 3 execution.*
