# ADR-007: Runtime Async, Native OpenTelemetry, and Response Compression

## Status

Accepted (Phase 6 of the .NET 11 modernization, 2026-12-19).

## Context

Phase 6 turns on three .NET 11 runtime features. Each had a plausible reason to hold back, so each
decision records what was measured instead of assumed.

## Decision

### 1. runtime-async is on for every project

`<Features>$(Features);runtime-async=on</Features>` sits in `Directory.Build.props`, so it applies to
all 6 projects including the test project. It was not scoped to non-test projects because nothing broke
(`measured`):

- Release build: 0 warnings, 0 errors.
- Full suite: 64/64 passed in 2m 16s, against 64/64 in 2m 10s before the change. The 6 s gap is within
  run-to-run noise for a Testcontainers suite.
- No incompatibility surfaced with xUnit v3, Testcontainers, EF Core, or RabbitMQ.Client.

### 2. Native ASP.NET Core telemetry replaces `OpenTelemetry.Instrumentation.AspNetCore`

A temporary `ActivityListener`/`MeterListener` probe (since deleted) compared the runs with and without
the package 1.22.0 (`measured`):

- The `Microsoft.AspNetCore` source emits `Microsoft.AspNetCore.Hosting.HttpRequestIn` server spans with
  `http.request.method`, `url.scheme`, `url.path`, `http.route`, `http.response.status_code`,
  `server.address`, `server.port`, `network.protocol.version`, and on an exception `error.type` plus
  Status=Error. The tag sets were identical either way.
- The Hosting meter emits `http.server.request.duration` with route, status, and method tags.
- What the package still adds (Filter, Enrich, and RecordException hooks, its own `url.query` redaction)
  is unused here, so the package was removed. Tracing calls `AddSource("Microsoft.AspNetCore")`; metrics
  call `AddMeter` for the Hosting, Server.Kestrel, Routing, Diagnostics, RateLimiting, Authentication,
  Authorization, Identity, and MemoryPool meters.
- The Kestrel and Diagnostics meters were not observable under TestServer, so they are `inferred` to work
  on a real host.

### 3. Response compression with `EnableForHttps = true`

`ApiModule.AddApi` registers `ZstandardCompressionProvider`, `BrotliCompressionProvider`, then
`GzipCompressionProvider`, in that order, and `Program.cs` calls `UseResponseCompression()` after
`UseForwardedHeaders` and before `UseRateLimiter`. The MIME list is `ResponseCompressionDefaults.MimeTypes`
(already has `application/json`) plus `application/problem+json`.

Compressing over TLS invites BREACH, which needs three things together: a secret reflected in a
compressed body, attacker-controlled input in the same body, and ambient credentials (cookies) so a
cross-site page can make the victim's browser repeat the request. This API authenticates with Bearer
tokens in the `Authorization` header only, and it has no antiforgery tokens. The Identity API group
(`/api/defaultauth/login?useCookies=true`) could issue an Identity application cookie, but
`Program.cs` sets `DefaultAuthenticateScheme` to JWT Bearer and no endpoint names the cookie scheme, so
that cookie authenticated nothing (Phase 9 removed the group, [ADR 012](012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md)). A cross-site page therefore cannot make the browser send an
authenticated request (`inferred` from the auth setup, not a pen test). TLS terminates at Traefik.

Residual risk: responses that carry secrets (login and refresh tokens, 2FA setup keys) are compressed
too. They are safe only because of the Bearer-only property above. If cookie auth is ever added, revisit
this decision before shipping it.

Order is zstd, Brotli, Gzip: ASP.NET Core picks the first provider the client accepts at equal quality,
and zstd costs the least CPU for a comparable ratio (`inferred`, not benchmarked here). All three keep the default level, which the
framework documents as `Fastest` for Brotli and Gzip. A JSON API compresses per request, so latency and
CPU matter more than the last few percent of size, and no measurement justified a higher level.

## Consequences

### Positive

- Smaller JSON and OpenAPI payloads with no change to routes, status codes, or payload shapes.
- One `AddMeter` list shows the built-in server metrics without an extra package.

### Negative

- The BREACH argument rests on staying Bearer-only; it is a standing constraint on future auth work,
  including any change that lets the Identity application cookie authenticate an endpoint.
- Dropping the package loses its Filter/Enrich hooks if a later need arises.

### Mitigations

- `.claude/rules/security.md` already forbids custom auth schemes, so cookie auth would be a visible change.
- Re-adding the instrumentation package is a one-line change if the hooks are ever needed.
