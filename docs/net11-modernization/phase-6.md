# Phase 6 - .NET 11 Runtime, Observability, Security & CI Gate

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- Runtime async: `<Features>runtime-async=on</Features>` enabled and verified cleanly across production projects (async stack traces collapsed, all tests green).
- ASP.NET Core 11 observability & transport: native OpenTelemetry tracing via `Microsoft.AspNetCore` `ActivitySource` (probe whether `OpenTelemetry.Instrumentation.AspNetCore` can be removed without losing ASP.NET Core metrics!), **Zstandard (`zstd`)** response compression active, and **`[ShortCircuit]`** `/health/live` + `/health/ready` probes bypassing auth, rate limiting, and logging.
- Security hardening: `app.UseHsts()` (non-Development), `app.UseStatusCodePages()` (RFC 9457 for framework 401/403/404), explicit CORS policy, and documented `ForwardedHeaders` posture.
- CI & HTTP test coverage: `.github/workflows/ci-cd.yml` runs `dotnet format --verify-no-changes`, `dotnet build`, and `dotnet test`; HTTP integration tests cover all feature groups (`Bookings`, `ClinicBookings`, `Clinics`, `Employees`, `Auth`, `Health`, `OpenAPI`).

## Root Causes Observed
1. **Unadopted .NET 11 runtime & ASP.NET Core 11 capabilities (`Program.cs:79-92`, `Directory.Build.props`):**
   - User assemblies still emit classic compiler async state machines instead of .NET 11 runtime async (`<Features>runtime-async=on</Features>`).
   - `Program.cs` still relies on `OpenTelemetry.Instrumentation.AspNetCore` for tracing instead of evaluating ASP.NET Core 11's native `Microsoft.AspNetCore` activity source.
   - Response compression (`zstd`, `br`, `gzip`) is not configured.
   - `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` is installed, yet `/health/live` and `/health/ready` are not mapped at all.
2. **Security & CI drift (`.github/workflows/ci-cd.yml:24-25`, `Program.cs:345-372`):**
   - `app.UseHsts()` and `app.UseStatusCodePages()` are missing.
   - `.github/workflows/ci-cd.yml` skips `dotnet test` with an outdated comment saying no test project exists.
   - `Clinics`, `Employees`, `ClinicBookings`, and key `Auth` flows (refresh session cap, 2FA, unauthorized/forbidden boundaries) lack `WebApplicationFactory` integration tests.

## Planned Changes
1. **Enable Runtime Async & Probe Native OpenTelemetry:**
   - Enable `<Features>runtime-async=on</Features>` in `Directory.Build.props` (non-test or all projects; test compatibility with xUnit v3 + Testcontainers + EF Core + RabbitMQ in a quick probe first and record findings).
   - Probe ASP.NET Core 11 native OpenTelemetry tracing (`tracing.AddSource("Microsoft.AspNetCore")`): check whether ASP.NET Core's built-in `Microsoft.AspNetCore.Hosting` / `Microsoft.AspNetCore.Routing` meters cover metrics natively too, so `OpenTelemetry.Instrumentation.AspNetCore` can be removed cleanly without losing spans or HTTP metrics (if metrics still need the instrumentation package, document the measured finding and keep only what is required).
2. **Zstandard Response Compression & `[ShortCircuit]` Health Probes:**
   - Wire `AddResponseCompression(options => options.EnableForHttps = true)` (note BREACH tradeoff for authenticated endpoints: either keep `EnableForHttps = false` / compress only public JSON/OpenAPI responses, or document the exact security choice clearly per `security-vulnerability-review-catalog.md`!) with `ZstandardCompressionProvider` + `BrotliCompressionProvider` + `GzipCompressionProvider` and `app.UseResponseCompression()`.
   - Wire `AddHealthChecks().AddDbContextCheck<PatientBookingDbContext>("database", tags: ["ready"])` and map:
     - `/health/live` (liveness: no DB check, `[ShortCircuit]` / `.ShortCircuit()`, `.AllowAnonymous()`, `.ExcludeFromDescription()`)
     - `/health/ready` (readiness: filtered to `"ready"` tag, `[ShortCircuit]` / `.ShortCircuit()`, `.AllowAnonymous()`, `.ExcludeFromDescription()`)
   - Remove `AspNetCore.HealthChecks.UI.Client` if unused after writing a clean minimal JSON health response writer (keeping zero dead packages).
3. **Security Hardening, Container Check, CI Pipeline & Full Endpoint Test Coverage:**
   - Add `if (!app.Environment.IsDevelopment()) { app.UseHsts(); }`, `app.UseStatusCodePages()`, and explicit configurable CORS policy (`Cors:AllowedOrigins`).
   - Add `WebApplicationFactory` integration tests covering:
     - `/health/live` (200) and `/health/ready` (200) bypassing auth/rate-limiting
     - `/openapi/v1.json` returning OpenAPI `3.2.0`
     - `Clinics` (anonymous GET, authorized admin POST/PUT/DELETE, 401/403 checks)
     - `Employees` (authorized CRUD + 401/403 checks)
     - `ClinicBookings` (staff booking creation/cancellation + tenant/clinic isolation)
     - `Auth` refresh session absolute-lifetime cap + invalid-binding 400 `ProblemDetails` check + `zstd` compression check
   - Update `.github/workflows/ci-cd.yml` to run `dotnet format PatientBooking.App.slnx --verify-no-changes`, `dotnet build PatientBooking.App.slnx -c Release --no-restore`, `dotnet test PatientBooking.App.slnx -c Release --no-build` (on `ubuntu-latest` where Docker is available for Testcontainers), and the Docker image build check.
   - Verify `Dockerfile` builds cleanly (`docker build .` if Docker Desktop is running) and `docs/deployment.md` reflects the new `PatientBooking.Api.Infrastructure` migration project path.

## Verification Gate (Phase 6)
- Build: `dotnet build PatientBooking.App.slnx -c Release` passes with **0 warnings / 0 errors** under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, and `<Features>runtime-async=on</Features>`.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests (Docker Desktop running): Full `PatientBooking.Api.Tests` suite passes (**all 24 baseline tests + all new Phase 3 & Phase 6 tests**).
- Roslyn MCP: `get_project_graph` (clean inward 5-project graph), `get_endpoint_map` (**0 unmarked auth routes**, **0 MVC controllers**), `get_diagnostics` (**0**), `detect_antipatterns` (**0 high-confidence**, **0 `AP009`**), `get_nuget_packages` (**0 unused packages**).
- Docker: `docker build -t patientbooking-api:verify .` succeeds (verify `--migrate` entrypoint still works).
- Close-out: Update `docs/net11-modernization-handoff.md` marking Phase 6 `DONE` with new lessons, fill Phase 6 results below, and end with a ready-to-paste Phase 7 prompt referencing `AGENTS.md`, `docs/net11-modernization-handoff.md`, and ONLY `docs/net11-modernization/phase-7.md`.

---

## Completed Implementation & Empirical Results (filled at Phase 6 close-out)
Executed 2026-12-19 on `master` (committed as `57de789`..`5a3956d`), task by task from [phase-6-tasks.md](phase-6-tasks.md).

### What changed
- **Runtime async (Task 1):** `<Features>$(Features);runtime-async=on</Features>` in `Directory.Build.props`, all 6 projects including tests. No incompatibility, so it was not scoped (`measured`: Release 0/0, 64/64 in 2m 16s vs 2m 10s baseline).
- **Native OpenTelemetry (Task 2):** tracing uses `AddSource("Microsoft.AspNetCore")`; metrics use `AddMeter` for the built-in Hosting, Server.Kestrel, Routing, Diagnostics, RateLimiting, Authentication, Authorization, Identity, and MemoryPool meters. `OpenTelemetry.Instrumentation.AspNetCore` removed after a listener probe showed identical span tags with and without it (ADR 007).
- **Compression (Task 3):** zstd, Brotli, Gzip (default `Fastest` levels), `EnableForHttps = true`, `application/problem+json` added to the MIME list, `UseResponseCompression` after forwarded headers. BREACH rationale (Bearer-only; the Identity API cookie authenticates nothing) in ADR 007.
- **Health (Task 4):** `/health/live` (no checks) and `/health/ready` (`DatabaseReadinessHealthCheck` via `CanConnectAsync`, 503 when down), both `.ShortCircuit().AllowAnonymous().ExcludeFromDescription()`, status-only JSON. No health packages were installed, so none needed removing.
- **Security (Task 5, risk list):** HSTS outside Development placed after `UseForwardedHeaders`; `Problems.WriteEmptyStatusProblemAsync` gives empty 401/403/404/415 a ProblemDetails body via `TryWriteAsync`; fail-closed CORS (`Cors:AllowedOrigins`, exact origins validated at start, no credentials); `App:PublicBaseUrl` (exact https origin required outside Development via `ValidateOnStart`) drives `ICurrentUser.Origin`; `App__PublicBaseUrl: ${PUBLIC_BASE_URL}` in compose and `.env.example`.
- **CI fixture and flake (Task 6):** `BookingEndpointTestFixture` injects random JWT and lookup keys and the container connection string through `UseSetting`, so tests need no user secrets; `MessagingTestFixture` uses `PoolBlockingPeriod=NeverBlock`.
- **Tests (Task 7):** 80 new tests in `HealthAndOpenApiEndpointTests`, `ClinicEndpointTests`, `EmployeeEndpointTests`, `ClinicBookingEndpointTests`, `AuthPipelineEndpointTests`, plus `ProblemDetailsAssertions` and admin/employee/clinic/patient fixture helpers. Covers cross-clinic isolation (404, other clinic's booking untouched), employee 403 on admin routes, CORS allow/deny, forged-Host link origin. `RefreshTokenSessionCapEndpointTests` already covered the refresh cap.
- **CI (Task 8):** `.github/workflows/ci-cd.yml` runs format, Release build, and `dotnet test -c Release --no-build`; permissions stay `contents: read`, no secrets.
- **Docs (Task 9):** `docs/deployment.md` (PUBLIC_BASE_URL, CORS, HSTS, health), `AGENTS.md` invariants, `minimal-api` skill (both copies), `dotnet-whats-new.md` verify marks, ADR 007.

### Verification gate (final tree, `measured`)
| Check | Result |
|---|---|
| `dotnet build PatientBooking.App.slnx -c Release` | 0 warnings, 0 errors |
| `dotnet format PatientBooking.App.slnx --verify-no-changes` | exit 0 |
| `dotnet test PatientBooking.App.slnx` | total 144, failed 0, succeeded 144, skipped 0 (4m 20s) |
| `dotnet ef migrations has-pending-model-changes` | "No changes have been made to the model since the last migration." |
| `dotnet list ... package --vulnerable --include-transitive` | none |
| `/openapi/v1.json` | byte-identical to the Task 1 snapshot (SHA-256 `1D25D2E9…B41A`), 3.2.0, 39 operations, no `/health` path |
| Live smoke (Development) | `/health/live` 200, `/health/ready` 200, `Content-Encoding: zstd`, 401 `application/problem+json` + `WWW-Authenticate: Bearer`, no HSTS in Development; HSTS present in Production behind `X-Forwarded-Proto: https` (Task 5 smoke) |
| Navigator (after reload) | 6-project inward graph; 39 `minimal-api` routes, 0 unmarked, 0 controllers (`MapHealthChecks` routes are not listed, lesson 48); `detect_antipatterns` over 220 production files: 0 high + 11 medium (all AP005), 0 AP009; `get_diagnostics` 208 errors, every one a lesson-22 C# 15 parse artifact (`closed`/`union`/`Outcome`/`AppError`/`Success`), none in a Phase 6 file |
| Docker | `docker build -t patientbooking-api:verify .` succeeded, no NETSDK1064; `docker compose config --quiet` exit 0; the image's `dotnet PatientBooking.Api.dll --migrate` in Production without `App:PublicBaseUrl` reached `MigrateAsync` and failed only on the unreachable SQL host (`SqlException`, no `OptionsValidationException`) |
| CI | workflow edited and each command run locally; not yet run on GitHub Actions (Linux runner unverified until pushed) |
| Other | 0 discard arms in production code; 0 CR bytes in new/edited files (`Directory.Packages.props` normalized from CRLF to LF, `i/lf w/lf`); `.claude/skills/` == `.agents/skills/` |

### Open items for JP
- **Identity API host trust (`inferred` from ASP.NET Core source, GPT-6.3 Astra review):** `MapIdentityApi` under `/api/defaultauth` builds its own confirmation links from the request host, bypassing `App:PublicBaseUrl`. Behind Traefik's Host routing it is hard to reach, but fixing it means removing or changing those routes, which needs your approval.
- **Development link-origin fallback is untested:** the shared fixture now sets `App:PublicBaseUrl`, and `HttpContextCurrentUser` is internal with no `InternalsVisibleTo`.
