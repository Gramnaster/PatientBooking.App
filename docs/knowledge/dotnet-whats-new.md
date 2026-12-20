# What's new: .NET 11, C# 15, ASP.NET Core 11, EF Core 11

Checked 2026-12-18 against Microsoft Learn: "What's new in C# 15", ".NET 11 overview / runtime /
libraries / SDK", "What's new in ASP.NET Core 11" (`/aspnet/core/release-notes/aspnetcore-11`),
and "What's new in EF Core 11". This repo targets `net11.0`, `LangVersion` 15.0, SDK 11.0.1xx.
Items marked **(verify)** come from the ASP.NET Core page, which was only partly read verbatim;
confirm the exact API on the page or in IntelliSense before first use. Nothing here is used in
the code yet unless it says so.

## C# 15

| Feature | Shape | Use here |
|---|---|---|
| Union types | `public union Pet(Cat, Dog, Bird);` implicit conversion from each case; `switch` over a union is exhaustiveness-checked | Phase 3: replace string `ErrorCodes` outcomes |
| Closed classes | `public closed record class BookingOutcome;` implicitly abstract; cannot combine with `sealed`/`static`; `switch` over its derived types is exhaustiveness-checked | Phase 3 alternative when cases carry shared members |
| Extension indexers | `extension(IEnumerable<int> s) { public int this[int i] => ...; }` (extension blocks from C# 14) | Rarely |
| Collection expression arguments | `List<int> l = [with(capacity: n), .. values];` | Pre-sized collections |
| Labeled `break`/`continue` | `outer: for (...) { for (...) { continue outer; } }` | Replace flag variables in nested loops |
| Memory safety rules | Preview only: `<LangVersion>preview</LangVersion>` + `updated-memory-safety-rules` feature | Not here |

C# 14 features (field-backed properties with `field`, extension blocks, `nameof` on open
generics, null-conditional assignment `a?.B = c`, implicit span conversions) are all available.

## Runtime and SDK

- **Runtime async:** `<Features>runtime-async=on</Features>` in a `PropertyGroup` compiles async
  methods to runtime-managed async (no compiler state machine). `EnablePreviewFeatures` is no
  longer required on `net11.0`; opt out with `<UseRuntimeAsync>false</UseRuntimeAsync>`. The
  `DOTNET_RuntimeAsync` env vars were removed. Phase 6 turns it on here; measure before/after.
- **Hardware baseline:** x64 now requires x86-64-v2; Windows Arm64 requires LSE. Older CPUs fail
  to start .NET 11 apps.
- **`dotnet test` on MTP:** `global.json` `"test": { "runner": "Microsoft.Testing.Platform" }`
  (used here). New exit codes: 3 = timeout, 13 = max failed tests reached. xUnit v3 templates
  default to MTP. An experimental affected-tests mode needs `DOTNET_CLI_ENABLE_AFFECTED_TESTS=1`.
- **`dotnet new mcpserver`:** SDK template for a Model Context Protocol server **(verify)**.
- **`dotnet new tool-manifest`** writes `dotnet-tools.json` at the current folder on SDK 11
  (`measured`); this repo keeps it in `.config/`.

## Libraries

- **System.Text.Json unions:** C# unions serialize as the bare case value; deserialization uses
  `[JsonUnion(TypeClassifier = typeof(JsonUnionTypeStructuralClassifier))]` to pick a case.
- **JSON Lines:** `JsonSerializer.SerializeAsyncEnumerable(stream, items, topLevelValues: true)`
  writes one JSON value per line (default `false` still writes an array).
- **LINQ:** `FullJoin` on `Enumerable`, `Queryable`, and `AsyncEnumerable`, alongside
  `LeftJoin`/`RightJoin` (.NET 10) and tuple-returning `Join` overloads.
- **Async validation:** `AsyncValidationAttribute`, `IAsyncValidatableObject`
  (`ValidateAsync` yields `ValidationResult`s), and `Validator.ValidateObjectAsync`.
- **Zstandard:** `System.IO.Compression.ZstandardStream`, `ZstandardEncoder`/`Decoder`,
  `ZstandardDictionary.Create`.
- **Regex:** `RegexOptions.AnyNewLine` treats `\r\n`, `\r`, and `\n` as line ends.
- **Experimental:** `TlsBufferSession`/`TlsSocketSession`, composite ML-KEM and HPKE crypto APIs.

## ASP.NET Core 11

- **OpenAPI 3.2 by default** from `Microsoft.AspNetCore.OpenApi`; revert per document with
  `AddOpenApi(o => o.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1)`. Scalar renders 3.2.
- **OpenAPI details:** `[Obsolete]` endpoints get `deprecated: true`; binary responses
  (`.Produces<FileContentResult>(contentType: "application/octet-stream")`) get
  `type: string, format: binary`; `TypedResults.ServerSentEvents(IAsyncEnumerable<SseItem<T>>)`
  documents an `itemSchema` (3.2 only) **(verify)**.
- **Validation:** `AddValidation()` source-generated validation for Minimal APIs now runs
  `AsyncValidationAttribute` and `IAsyncValidatableObject`; messages localize through
  `AddLocalization()`, customizable with `IValidationMessageFormatter` **(verify)**.
- **Minimal API binding failures** now flow through endpoint filters, so a filter can shape the
  400; `RouteHandlerOptions.ThrowOnBadRequest` stays `false` outside Development **(verify)**.
- **`[ShortCircuit]` attribute** (`[ShortCircuit]`, `[ShortCircuit(404)]`) on controllers,
  actions, or endpoints ends the pipeline right after routing, like `.ShortCircuit()`. Phase 6
  uses `.ShortCircuit()` for `/health/live` and `/health/ready` only.
- **HTTP `QUERY`:** map with `app.MapMethods("/search", ["QUERY"], handler)`; the method is still
  an IETF proposal **(verify)**.
- **Native tracing:** ASP.NET Core emits activities on the `Microsoft.AspNetCore` source; add
  `.WithTracing(t => t.AddSource("Microsoft.AspNetCore"))` instead of the
  `OpenTelemetry.Instrumentation.AspNetCore` package for traces. Metrics still come from the
  built-in meters (`AddMeter("Microsoft.AspNetCore.Hosting", ...)`) as in .NET 8+. Measured in
  Phase 6 (ADR 007): native spans carry the same semantic-convention tags as the 1.22.0 package,
  which this repo dropped.
- **Zstandard compression:** response compression and request decompression gain a `zstd`
  provider (`ZstandardCompressionProvider`, options type `ZstandardCompressionProviderOptions`);
  measured in Phase 6, where `Accept-Encoding: zstd` returns `Content-Encoding: zstd`.
- **SignalR:** server `EnableAuthenticationRefresh = true` in `MapHub` options with client
  `WithAuthenticationRefresh(...)` re-authenticates long-lived connections; client
  `InvokeAsync(..., cancellationToken)` can now cancel non-streaming invocations **(verify)**.
  This repo has no hubs yet.
- **Blazor-only changes** (Virtualize `OverscanCount` 15, QuickGrid sort links, template
  antiforgery) do not affect this API.

## EF Core 11

- **Complex types as keys and in indexes:** `HasKey(c => c.CustomerId.Value)`,
  `HasIndex(c => c.Address.PostalCode)`, collection paths such as `HasIndex("Items[].Sku")`.
- **Nested property chaining in configuration:** `.Property(e => e.Details.Description)`.
  (Lambda setters for `ExecuteUpdateAsync` are an EF Core 10 feature, not new in 11.)
- **To-one join pruning:** split queries drop unneeded to-one joins and redundant `ORDER BY` keys.
- **`MaxByAsync` / `MinByAsync`:** `await db.Bookings.MaxByAsync(b => b.AppointmentStartUtc, ct)`.
- **SQL Server full-text:** `HasFullTextCatalog`, `HasFullTextIndex(...).UseKeyIndex(...)
  .UseCatalog(...)`, `FreeTextTable`, `ContainsTable`.
- **SQL Server vector search:** `HasVectorIndex`, `VectorSearch`, `WithApproximate`
  (experimental, `EF9105`); hybrid search combines vector and ranked full-text with reciprocal
  rank fusion. `SqlVector<T>` columns are no longer loaded by default; set `IsAutoLoaded`.
- **JSON:** `EF.Functions.JsonContains()` (experimental, `EF9106`); `JSON_CONTAINS` translation
  needs `UseCompatibilityLevel(170)`.
- **Breaking:** `UseSqlServer` defaults to compatibility level 160.
- **Tooling:** `dotnet ef database update <Name> --add` creates and applies a migration in one
  step (PMC: `Update-Database -Migration <Name> -Add`). This repo does not use it: every
  migration is read before it is applied (`ef-core` skill). `dotnet-ef` is pinned locally at 11.x.

## Not in this release (claims to correct when seen)

- "OpenAPI 3.1 is the default": true for ASP.NET Core 10, not 11.
- "Lambda chaining in `ExecuteUpdate` is new in EF Core 11": it shipped in EF Core 10.
- "ASP.NET Core 11 emits native OpenTelemetry metrics": the new native piece is tracing.
- "Stay on `net10.0` (LTS) by default": this repo has moved to `net11.0` (STS); new projects pick
  per support needs.
