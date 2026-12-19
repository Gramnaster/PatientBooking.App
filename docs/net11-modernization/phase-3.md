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

Status: DONE 2026-12-19, committed on `master` (`e310cd0`..`26bf2b1`). Decision record:
[ADR-006](../../.claude/knowledge/decisions/006-csharp15-union-outcomes.md).

### Baseline before any edit (`measured`)
- `master` at `ca94595`, tree clean apart from `.claude/settings.local.json`. Docker 29.10.1 running.
- `dotnet test PatientBooking.App.slnx`: **29/30**, the SQL-outage recovery test failed (3m 19s). Alone it
  failed again (1m 17s), then passed (46s). No code had changed, so this is the lesson-19 flake, now
  extended in the handoff.

### Probe (`measured`, throwaway `_probe` project inside the repo tree, deleted afterwards)
- `abstract closed record` → CS9384 (`closed` is implicitly abstract). `closed record` builds.
- `union Outcome<T>(Success<T>, AppError)` builds; CA1815 fires (a union is a struct) until the union
  body implements value equality. Union bodies accept members and interfaces.
- Missing case → CS8509 for a switch over `AppError` and over the union; the compiler reports the
  uncovered closed subtype (`ConflictError`) through the union.
- `field`-backed setter and `[with(StringComparer.OrdinalIgnoreCase), .. tags]` compile clean.
- Navigator (after the real types landed in Common): 71 false CS errors in Common, `AppError` not
  found, `Outcome` listed as a method of `<invalid-global-code>`. 0.15.0 is the latest release.

### What changed
1. **Results** (`PatientBooking.Api.Common/Results/`): `Result`, `ResultError`, and `Enums/ErrorCodes`
   deleted. New `closed record AppError(Code, Detail)` with `BadRequestError`, `UnauthorizedError`,
   `ForbiddenError`, `NotFoundError`, `ConflictError`; `Success` (singleton), `Success<T>`;
   `union Outcome(Success, AppError)` and `union Outcome<T>(Success<T>, AppError)`.
   `Validation` and `Unprocessable` had no producer and were not carried over.
2. **Mapping** (`PatientBooking.Api/Controllers/`): `AppErrorStatusCodes.For` and both
   `BaseApiController.ToActionResult` switches have no discard arm. Each error keeps its status and
   `detail`; `ProblemDetails.Extensions["code"]` is new. Deleting the `ConflictError` arm fails the Api
   build with CS8509 (`measured`, arm restored).
3. **Codes**: `BookingErrors`, `ClinicErrors` (Domain); `AuthErrors`, `EmployeeErrors` (Application
   `Errors/`). Login failures share `auth.invalid-credentials`, refresh failures share
   `auth.invalid-refresh-token`.
4. **Entities**:
   - `Booking.Create` (fees and first-time surcharge, UTC appointment date) and `Booking.Cancel(now)`
     (rejects already-cancelled, 6-hour cutoff, soft-deletes booking and line items together).
     Both cancel paths call `Cancel` and save inline (a shared save helper raised two medium AP010
     findings, because the navigator could not see the save, and lesson 12 prefers inline saves).
   - `RefreshToken.Issue` (sliding expiry capped at the session end), `IsActive(now)` (now includes the
     session cap; a legacy row with no cap stays active until its own expiry), `Revoke(now, replacedBy)`
     (idempotent). `IsActive` previously read `DateTimeOffset.UtcNow` and ignored `TimeProvider`; it now
     takes the injected clock. The reuse check still runs before the active check.
   - `EmailOutboxMessage.MarkDispatched`, `RecordDispatchFailure`, `MarkExpired`, used by
     `EmailOutboxDispatcher` with the same attempt counting as before.
   - `Clinic.Create` (default week), `UpdateDetails`, `SoftDelete`, `ReplaceOperatingHours` (whole week
     validated before any day is applied); `ClinicOperatingHours.Validate` holds the window rule.
     Mapperly `ToClinic`/`UpdateClinic` removed because they wrote the now-private setters.
   - Creation-only fields are `init`; guarded state is `private set`. Attributes and `required`
     modifiers are untouched.
5. **C# 14/15 features**: one `extension(IEnumerable<IdentityError>)` block with a `FirstDescription`
   property replaces six copies of the "first Identity error" projection. Not adopted, with reasons:
   `field` (no property needs normalization; trimming `Clinic.Name` would change stored values and
   response bodies), `with(...)` collection arguments (the only comparer-constructed collection is the
   OpenAPI security-scheme dictionary initializer, which a collection expression does not shorten), and
   converting the two hand-written `IQueryable` mapper extensions (syntax only, no simplification).
6. **Not implemented: `EmailOutboxMessage.IsExpired(now)`.** Expiry lives in the JSON envelope, not in a
   column, and adding one would change the EF model, which this phase forbids.
7. **Tests**: 33 new zero-Docker tests in `PatientBooking.Api.Tests/Domain/` (`BookingTests` 7,
   `RefreshTokenTests` 8, `ClinicTests` 7, `EmailOutboxMessageTests` 3, `AppErrorMappingTests` 8 incl. a
   5-row theory and a reflection check that every `AppError` subtype has a row). Existing tests: three
   seeds now call the `Clinic`/`ClinicOperatingHours` constructors, and `BookingProjectionTests` asserts
   `Assert.IsType<Success<GetBookingDto>>` instead of `IsSuccess` + `Value!` (same strength). New
   Docker test `ClinicMaterializationTests` loads the shared clinic with its hours and checks EF Core
   binds the new constructors. New test floor: **64**.
8. **Docs/rules**: `AGENTS.md`, `.claude/rules/{architecture,error-handling,coding-style,workflow,agents}.md`,
   the `minimal-api` and `verify` skills (both copies of each, byte-identical; `verify` now ignores the
   navigator's C# 15 parse errors), ADR-006.

### Behavior notes (`inferred` from the code, covered by tests where noted)
- An Identity failure with an empty error list used to fall through to a 500; it now returns 400 with
  "The request was rejected." Identity never produces an empty list in practice.
- `DeleteClinicAsync` stamps `UpdatedAtUtc` and `DeletedAtUtc` from one clock read instead of two.
- `Booking.Cancel`'s already-cancelled branch is unreachable over HTTP (queries filter deleted rows,
  so the caller gets 404 as before); it guards direct callers and is unit-tested.
- `default(Outcome<T>)` holds no case; switching on it throws `SwitchExpressionException` (500). No
  service returns `default`.

### Verification gate (`measured`, 2026-12-19)
| # | Check | Result |
|:--|:--|:--|
| 1 | `dotnet build PatientBooking.App.slnx` | 0 warnings / 0 errors |
| 2 | `dotnet format PatientBooking.App.slnx --verify-no-changes` | exit 0 |
| 3 | `dotnet test PatientBooking.App.slnx` | Before the materialization test and inlined save: total 63, failed 0 (1m 45s). Final run: total 64, failed 1, succeeded 63 (3m 20s); the failure was the lesson-19 SQL-outage test, which then passed alone (40s). The 33 domain tests alone run in 0.9s |
| 4 | Navigator | `get_endpoint_map` 39 routes / 0 unmarked; `detect_antipatterns confidence=high` 0 (medium 18: AP005 11, AP009 7, same as the pre-Phase-1 baseline; a shared cancel-save helper briefly added 2 AP010, removed by inlining); `get_diagnostics` **not 0, unmet**: ~250 false CS errors because 0.15.0 cannot parse `union`/`closed` (handoff lesson 22) |
| 5 | `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` | "No changes have been made to the model since the last migration." |
| 6 | Legacy references / discard arm | 0 `ErrorCodes`/`ResultError`/`Result<`/`Result.*` hits in `*.cs`; 0 `_ =>` arms in `BaseApiController` and `AppErrorStatusCodes` |
| 7 | Docs | handoff, this file, rules, skill, ADR-006 updated |

Unchanged invariants: `--migrate` mode, the outbox → `email-delivery` pipeline (dispatcher uses the new
entity methods; consumer untouched), Data Protection purpose string and app name, explicit
`.Select(...)` PII projections (`BookingProjectionTests` green), routes and status codes.
