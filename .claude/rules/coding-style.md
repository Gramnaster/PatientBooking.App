---
paths:
  - "**/*.cs"
description: >
  C# 15 (net11.0) style for this repository, comment conventions, and the analyzer
  traps its warnings-as-errors, AnalysisMode=All build hits most often.
---

# C# style

## Shape

- File-scoped namespaces. One top-level type per file, named after the type.
- `internal` by default. Make a type `public` only when another assembly, DI resolution from the test assembly, or the test framework needs it.
- `sealed` on every class not built for inheritance.
- Primary constructors for injected dependencies. The parameter is the field, so write no `_field` copies.
- `sealed record` for request and response DTOs and value objects.
- Member order: constants, fields, constructors, properties, public methods, private methods.
- Avoid `out` parameters; compute the value where it is used or return a tuple.

## Expressions

- `var` when the right side names the type; an explicit type when it does not (`HttpResponseMessage response = await ...`).
- Collection expressions (`[]`, `[.. items]`) over constructor calls. Collection navigations are get-only with `= []`.
- Switch expressions and patterns over if/else chains. A closed set of outcomes is a C# 15 `union` or a `closed` record hierarchy (`Outcome`, `AppError`), which the compiler checks for exhaustiveness. Never add a discard `_` arm to a switch over them.
- `TimeProvider` for time (never `DateTime.Now`/`UtcNow` in new code) and `IHttpClientFactory` for HTTP.
- A method returning `Task` or `ValueTask` ends in `Async` and takes `CancellationToken` last.
- Log through `[LoggerMessage]` extension methods (`*LoggerExtensions.cs` beside the class) with PascalCase placeholders. No PII at Information level or below.

## Comments

Comments say why, in one brief line where possible. SonarAnalyzer S125 is disabled (`.editorconfig`) because it misread narrative comments as dead code; delete real commented-out code in review instead. Habits that keep comments reading as prose:

- Use `→` for "leads to", never `->`. Prefer periods over semicolons between clauses.
- Never end a comment line with `);`, and avoid dot-prefixed call notation such as `.IsConcurrencyToken()` in prose.
- Keep illustrative code in design notes as prose or pseudo-code, not compilable C#.

## Analyzer traps

Production projects run SonarAnalyzer, Roslynator, Meziantou, AsyncFixer, IDisposableAnalyzers, SharpSource, ErrorProne.NET, and curb over the SDK analyzers at `AnalysisMode=All`. The test project runs only the SDK set. `.editorconfig` turns off MA0004, CA2007 (no `ConfigureAwait` needed), CA1062 (nullable reference types already enforce it), CA1000, MA0018, MA0038, SS033, and S125, each with its reason.

| Rule | Trigger | Fix |
|---|---|---|
| CA1515 | `public` type in the Api project | Make it `internal`. Background services and tests are exempt in `.editorconfig`, and `Problems`/`OutcomeResults` keep scoped suppressions for `AppErrorMappingTests`; `Program` keeps a scoped suppression for `WebApplicationFactory<Program>` |
| CA1812 | Internal class only created by DI or a generic registration | `[SuppressMessage("Performance", "CA1812", Justification = "Activated by ...")]` naming the registration |
| CA1819 | Array property | Return `IReadOnlyList<T>`; EF `[Timestamp] byte[]` keeps a scoped suppression |
| CA2227 | Settable collection property | Get-only with an initializer |
| CA2234 | `HttpClient` call with a string URL | `new Uri(path, UriKind.Relative)` |
| CA1307 / CA1865 | `IndexOf(char, int)` | Search a span: `text.AsSpan(start).IndexOf('"')` |
| CA1848, CA2254, CA2017 | Interpolated or non-constant log message | `[LoggerMessage]` method |
| CA1305, CA1309, CA1310 | Culture-sensitive formatting or comparison | `CultureInfo.InvariantCulture`, `StringComparison.Ordinal`, or `string.Create(CultureInfo.InvariantCulture, $"...")` |
| CA1031 | `catch (Exception)` | Catch the specific type; at a host or retry boundary, `#pragma` with a one-line reason |
| CA2016 | Async call omits an available `CancellationToken` | Pass `ct` |
| AsyncFixer01/02 | Needless `async`, or blocking `.Result`/sync I/O in async code | Return the task, or await the async API |
| IDISP001, IDISP004, CA2000 | Created `IDisposable` never disposed | `using`/`await using`, or own it in a field and dispose it with the owner |
| MA0051 | Method over the `.editorconfig` limit (120 lines / 80 statements) | Extract a named private helper; keep behavior and statement order identical |
| S3267 | `foreach` whose whole body is one `if` | Filter with `.Where(...)` |
