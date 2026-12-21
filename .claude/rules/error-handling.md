---
paths:
  - "**/*.cs"
description: >
  Enforces Outcome results for expected failures, ProblemDetails for HTTP errors,
  and boundary-only exception handling in .NET projects.
---

# Error Handling Rules

## Outcome Results Over Exceptions

- **DO** return an `Outcome`/`Outcome<T>` for expected failure paths (not found, validation, conflict).
  Rationale: Exceptions are expensive and hide control flow. Outcomes make failure explicit in the type system.

- **DON'T** use try-catch for flow control. If you can predict the failure, return an `AppError`.
  Rationale: try-catch obscures the happy path and makes code harder to reason about.

- **DO** give every failure a typed case and a stable `<module>.<reason>` code (`bookings.not-found`).
  Rationale: Typed errors enable consistent mapping to HTTP status codes, and stable codes let clients branch without parsing text.

**In this repo:** `PatientBooking.Api.Common/Results/` holds the C# 15 unions `Outcome(Success, AppError)` and `Outcome<T>(Success<T>, AppError)`, and the `closed record AppError(Code, Detail)` with five sealed cases: `BadRequestError` (400), `UnauthorizedError` (401), `ForbiddenError` (403), `NotFoundError` (404), `ConflictError` (409). Codes live in catalogs (`BookingErrors`, `ClinicErrors` in Domain; `AuthErrors`, `EmployeeErrors` in Application `Errors/`). `Problems.StatusCodeFor` (`PatientBooking.Api/Errors/Problems.cs`) maps each case with no discard arm, and `Problems.For` returns a `ProblemHttpResult` with the code in `extensions.code`; `OutcomeResults.ToOk`/`ToNoContent` switch over the unions the same way. Validation 400s carry `code: validation-failed`. A new case fails the build (CS8509) until it is mapped. Failures that must not reveal account state share one code: every login failure is `auth.invalid-credentials`, every refresh failure `auth.invalid-refresh-token`.

## ProblemDetails for HTTP Responses

- **DO** return ProblemDetails (RFC 9457) for all HTTP error responses.
  Rationale: Industry standard format that clients can parse consistently across endpoints.

- **DON'T** return bare strings or ad-hoc JSON for errors.
  Rationale: Inconsistent error shapes break client error handling and make debugging harder.

## Exception Handling Boundaries

- **DO** verify `app.UseExceptionHandler()` + `IExceptionHandler` exists in Program.cs for EVERY web project (here: `Handlers/GlobalExceptionHandler.cs` with `AddProblemDetails()`). If missing, scaffold it immediately.
  Rationale: Without a global handler, unhandled exceptions leak stack traces in production.

- **DON'T** catch bare `Exception` unless at the application boundary (middleware/top-level handler).
  Rationale: Broad catches swallow bugs silently. Only the outermost layer should catch everything.

- **DON'T** catch and rethrow without adding context. Either handle it or let it propagate.
  Rationale: Catch-and-rethrow without value destroys stack traces and adds noise.

## Boundary Validation

- **DO** validate at system boundaries: API input, external service responses, file/config data.
  Rationale: Bad data should be rejected at the edge before it corrupts internal state.

- **DON'T** defensively validate inside internal/private methods.
  Rationale: Internal code should trust validated data. Double-validation adds noise without safety.

## Quick Reference

| Scenario | Approach |
|---|---|
| User input invalid | FluentValidation at the boundary; a rule check returns `BadRequestError` |
| Entity not found | `NotFoundError` from the module catalog |
| Unhandled crash | IExceptionHandler middleware |
| External API failure | Catch specific exception, return an `AppError` |
| Concurrent update | `ConflictError` |
