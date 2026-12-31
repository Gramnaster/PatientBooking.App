---
paths:
  - "**/*.cs"
description: >
  Outcome results, ProblemDetails and stable error codes.
---

# Error handling

- Expected failures return `Outcome`/`Outcome<T>` with a closed `AppError` case and a stable
  `<module>.<reason>` code from the module's error catalog. No exceptions for flow control.
- HTTP errors are ProblemDetails with `extensions.code`, mapped in
  `PatientBooking.Api/Errors/Problems.cs`. Validation 400s use `validation-failed`.
- Failures that could reveal account state share one code: every login failure is
  `auth.invalid-credentials`, every refresh failure `auth.invalid-refresh-token`.
- Catch bare `Exception` only at a host boundary (`GlobalExceptionHandler`).
- Validate at boundaries, not again inside.
