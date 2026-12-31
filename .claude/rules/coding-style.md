---
paths:
  - "**/*.cs"
description: >
  C# 15 style, comments, and non-obvious analyzer fixes.
---

# C# style

- `.editorconfig` and the analyzers decide style. `internal` and `sealed` by default.
- Request and response DTOs are `sealed record`s. Do not copy primary-constructor parameters
  into fields. Avoid `out` parameters.
- Async methods end in `Async` and take `CancellationToken` last.
- Never add a discard arm to a switch over `Outcome` or `AppError`.
- Log through `[LoggerMessage]` extension methods.

## Comments

Say why, in one brief line. S125 is off, so delete commented-out code in review. Use `→`, not
`->`; avoid lines ending in `);` and dot-prefixed calls in prose.

## Analyzer traps

| Rule | Fix |
|---|---|
| CA1515 | Make Api types `internal`. `Problems`, `OutcomeResults` and `Program` keep scoped suppressions for tests |
| CA1812 | On a DI-only class, suppress with a justification naming the registration |
| CA1031 | Catch the specific type; at a host or retry boundary, `#pragma` with a reason |
| CA1307 / CA1865 | They conflict on `IndexOf(char, int)`: search `text.AsSpan(start)` |
| MA0051 | Extract a named private helper; keep statement order |
| IDISP001/004, CA2000 | `using`, or own it in a field and dispose with the owner |
