# ADR-006: C# 15 Union Outcomes Over String-Keyed Results

## Status

Accepted (Phase 3 of the .NET 11 modernization, 2026-12-19). Refines ADR-002 for this repo.

## Context

ADR-002 chose results over exceptions. Before Phase 3 the repo implemented it as `Result`/`Result<T>`
carrying `ResultError[]` with a free-form string `Code`. `BaseApiController.MapErrorsToResponse`
matched `nameof(ErrorCodes.*)` strings and fell through a `_ => 500` arm, so an unmapped failure only
showed up at runtime. Error codes were status names (`NotFound`, `Forbid`), not stable domain keys.

Alternatives considered:

- **Keep `Result<T>`, add an enum code.** Still needs a discard arm, and an enum value can be added
  without a compile error at the mapping site.
- **`closed record Outcome<T>` hierarchy.** Exhaustive, but loses the implicit conversions that let a
  service `return new NotFoundError(...)` or `return new Success<T>(value)` directly.
- **C# 15 `union Outcome<T>(Success<T>, AppError)` over a `closed record AppError`.** Exhaustive at
  both levels, and each case converts implicitly into the union.

A probe on SDK 11.0.101 with the full analyzer suite (`measured`) showed: `closed` cannot be combined
with `abstract` (CS9384); a union compiles to a struct, so CA1815 asks for value equality; a missing
case is CS8509 (an error under `TreatWarningsAsErrors`), including across assemblies; and the compiler
looks through the union into the closed subtypes ("`ConflictError` is not covered").

## Decision

- `PatientBooking.Api.Common/Results/`: `closed record AppError(Code, Detail)` with sealed cases
  `BadRequestError`, `UnauthorizedError`, `ForbiddenError`, `NotFoundError`, `ConflictError`;
  `Success` (singleton) and `Success<T>`; `union Outcome(Success, AppError)` and
  `union Outcome<T>(Success<T>, AppError)`, each implementing value equality for CA1815.
- Only cases with a producer exist. `Validation` and `Unprocessable` had none and were dropped; add a
  case when a rule needs it, and the build points at every mapping that must change.
- Codes are stable `<module>.<reason>` strings from catalogs: `BookingErrors` and `ClinicErrors` in
  Domain (entity rules use them), `AuthErrors` and `EmployeeErrors` in Application `Errors/`.
- `AppErrorStatusCodes.For` (public for tests) and `BaseApiController.ToActionResult` switch with no
  discard arm. Responses keep their status and `detail` and gain `extensions.code`.
- Codes must not reveal more than the message. All login failures share `auth.invalid-credentials`;
  all refresh failures share `auth.invalid-refresh-token`.

## Consequences

### Positive

- Adding an `AppError` case or an `Outcome` case fails the build at every unmapped switch.
- Clients can branch on `extensions.code` instead of parsing `detail`.
- Entity methods (`Booking.Cancel`, `Clinic.ReplaceOperatingHours`) return the same `Outcome`, so a
  rule's failure flows unchanged from Domain to HTTP.

### Negative

- `cwm-roslyn-navigator` 0.15.0 (latest published) cannot parse `union` or `closed`: it reports
  hundreds of false CS errors and resolves no `AppError`/`Outcome` symbols.
- CA1508 misreads each arm of a union `switch` inside an async method as always true.
- An `AppError` converts to both `Outcome` and `Outcome<T>`, so overloads on the two are ambiguous
  (CS0121).
- `default(Outcome<T>)` holds no case; switching on it throws `SwitchExpressionException` (500).

### Mitigations

- Treat `dotnet build` as the diagnostics authority for C# 15 files until the navigator ships a newer
  Roslyn; other navigator tools (endpoint map, antipatterns) still work.
- Suppress CA1508 at the one site with a `#pragma` naming the false positive; never rule-wide.
- Give helpers distinct names (`MapNoValue`/`MapValue`) instead of overloads.
- Services always return a case explicitly; never return `default`.
