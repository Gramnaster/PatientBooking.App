# Phase 6 Execution Plan: .NET 11 Runtime, Observability, Security & CI Gate

Companion to [phase-6.md](phase-6.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Execution mode: task-by-task under `/subagent-model-tiers` (`Gemini Neon (High)` orchestrates and reviews; `Gemini Helium` workers execute bounded verifiable units; cross-agent `GPT-6.3 Astra (xhigh)` via `codex exec` reviews risk-list diffs, falling back to a fresh `Gemini Neon (High)` subagent).

## Settled Decisions (Grilling Rounds 1 & 2, 2026-12-19)

| # | Decision | Resolution |
|---|---|---|
| Q1 | Phase scope | Keep Phase 6 (`.NET 11 Runtime, Observability, Security & CI`) separate from Phase 7 (`Aspire 17 + Dokploy Compose`). |
| Q4 | Status code pages on empty 401/403/404 | Extend `Problems` via `IProblemDetailsService` (never bare plain-text `UseStatusCodePages()`) to return RFC 9457 `ProblemDetails` for empty framework 401/403/404 responses, preserving `WWW-Authenticate` and `Allow` headers. |
| Q5 | `zstd` compression vs BREACH behind Traefik | Enable `ZstandardCompressionProvider` + Brotli + Gzip with `EnableForHttps = true` for JSON and OpenAPI responses (placed after `UseForwardedHeaders`, before endpoints); document Bearer-only (no-cookie) BREACH rationale in ADR `007`. |
| Q6 | DB readiness health check | Implement a small custom `IHealthCheck` calling `PatientBookingDbContext.Database.CanConnectAsync(ct)` plus a minimal JSON writer (zero new health-check NuGet packages). |
| Q7 / Q9 | Host-header trust & CORS | Add fail-closed `Cors:AllowedOrigins` (empty = deny cross-origin; populated = explicit origins + `AllowAnyMethod` + `AllowAnyHeader`, no `AllowCredentials`) and `App:PublicBaseUrl` (used by `HttpContextCurrentUser.Origin` when set; falls back to `Request.Scheme + Request.Host` only in Development; required via `ValidateOnStart` outside Development; wired via `App__PublicBaseUrl: ${PUBLIC_BASE_URL}` in `docker-compose.yml`). |
| Q8 | Self-contained CI tests | Generate ephemeral in-memory throwaway keys inside `BookingEndpointTestFixture` so `dotnet test` runs on GitHub Actions with zero `user-secrets` and zero CI secrets. |
| Q10 | Lesson 19 SQL-outage flake | Diagnose and fix the SqlClient connection-pool blocking period flake inside `MessagingTestFixture` without weakening any assertion in `EmailDeliveryConsumerTests`. |

## Global Invariants (Every Task)
- **Git boundary (overrides `plan-loop.md` feature-branch note):** Stay directly on `master`. Create no branches. Do NOT run `git commit`, `git push`, `git stash`, or `git reset`.
- **Line endings:** LF everywhere (Lesson 20). Never write CRLF.
- **Compiler bar:** `0 warnings / 0 errors` under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`.
- **Windows CLI:** Set `$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'` in every shell call. Stop `PatientBooking.Api.exe` after every live smoke run.
- **Diagnostics authority:** `cwm-roslyn-navigator` `0.15.0` cannot parse C# 15 `union`/`closed` (Lesson 22); `dotnet build` is the diagnostics authority, while `get_endpoint_map`, `detect_antipatterns`, and `get_nuget_packages` remain active gates.
- **Operational invariants:** Preserve manual `--migrate` CLI mode, `EmailOutboxMessage` -> `email-delivery` RabbitMQ pipeline, Data Protection purpose `"PatientBooking.Api.Domain.Security.PersonalDataProtector"` and app name `"PatientBooking.Api"`, explicit `.Select(...)` PII projections (`BookingProjectionTests`), `Outcome`/`AppError` unions with 0 discard arms, `ApiModule` / filter factories / `Problems`, and no PII logged at `Information` or below.
- **EF Core model:** Zero model changes (`dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` reports none).
- **Stop rule:** Stop after 3 failed tries at one problem and report to JP.

---

## Numbered Tasks

### Task 1: Preconditions, Baseline Capture & `runtime-async=on` Probe
- **Suggested tier:** `Gemini Helium (Low)` for baseline commands; `Gemini Helium (Medium)` for `Directory.Build.props` edit; `Gemini Neon (High)` reviews compatibility findings.
- **Exact files to create or edit:**
  - Edit: `Directory.Build.props` (add `<Features>runtime-async=on</Features>`).
- **Files NOT to touch:** `PatientBooking.Api/Program.cs`, any `.csproj`, any `.cs` file in `Common`/`Domain`/`Application`/`Infrastructure`/`Api`/`Tests`, `docker-compose.yml`, `.github/workflows/ci-cd.yml`.
- **Concrete invariants & constraints:**
  - Precondition check first: confirm Phase 5 is committed on `master` and `git status --short` has no unexpected dirty files (only `.claude/settings.local.json` and any untracked task-plan docs). Stop and report if Phase 5 is still uncommitted.
  - Before editing `Directory.Build.props`, capture: (a) baseline `dotnet test PatientBooking.App.slnx` (>= 64 passing, MTP summary; apply Lesson 19 retry rule only to the known SQL-outage test), (b) live `/openapi/v1.json` saved to a scratch path outside the repo (stop `PatientBooking.Api.exe` immediately after), and (c) Roslyn navigator `get_endpoint_map` (39 `minimal-api`, 0 unmarked) and `detect_antipatterns` (0 high, 0 AP009, 11 medium).
  - Probe `<Features>runtime-async=on</Features>` globally in `Directory.Build.props`. If xUnit v3 or Testcontainers hits a verified runtime-async incompatibility in the test assembly, scope `<Features>runtime-async=on</Features>` to non-test projects with a one-line comment recording the measured failure.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet test PatientBooking.App.slnx
  ```

### Task 2: Native OpenTelemetry Tracing & Meters Probe
- **Suggested tier:** `Gemini Helium (Medium)` implementer; `Gemini Neon (High)` evaluates measured span/metric findings before approving any package removal.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api/Program.cs` (OpenTelemetry `WithTracing` / `WithMetrics` block).
  - Edit (ONLY if measured probe proves zero lost spans and HTTP metrics): `PatientBooking.Api/PatientBooking.Api.csproj`, `Directory.Packages.props`.
- **Files NOT to touch:** `PatientBooking.Api.Common/**`, `PatientBooking.Api.Domain/**`, `PatientBooking.Api.Application/**`, `PatientBooking.Api.Infrastructure/**`, `PatientBooking.Api/Features/**`, `PatientBooking.Api/BackgroundServices/**`, `PatientBooking.Api/ApiModule.cs`.
- **Concrete invariants & constraints:**
  - Add ASP.NET Core 11 native `ActivitySource` (`tracing.AddSource("Microsoft.AspNetCore")`) and evaluate whether built-in meters (`Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Routing`, `Microsoft.AspNetCore.Diagnostics`, `Microsoft.AspNetCore.RateLimiting`) replace `OpenTelemetry.Instrumentation.AspNetCore` completely without losing HTTP request spans or metrics.
  - Keep `AddHttpClientInstrumentation()`, `AddSqlClientInstrumentation()`, `AddRuntimeInstrumentation()`, `UseOtlpExporter()`, and Serilog `.Enrich.WithSpan()` working.
  - Keep `OpenTelemetry.Instrumentation.AspNetCore` if measured evidence shows missing spans or metrics without it; record the exact measured result for ADR `007` and handoff lessons.
  - Leave `--migrate` early exit untouched. Zero unused NuGet packages (`get_nuget_packages`).
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  ```
  Plus a live local smoke check confirming startup and `/openapi/v1.json` succeed with zero OTel startup errors (stop `PatientBooking.Api.exe` immediately after).

### Task 3: Zstandard (`zstd`), Brotli & Gzip Response Compression + ADR `007`
- **Suggested tier:** `Gemini Helium (Medium)` implementer; `Gemini Neon (High)` reviews middleware order and ADR `007`.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api/ApiModule.cs` (register `AddResponseCompression` with `ZstandardCompressionProvider`, `BrotliCompressionProvider`, `GzipCompressionProvider`, `EnableForHttps = true`, JSON + ProblemDetails + OpenAPI MIME types).
  - Edit: `PatientBooking.Api/Program.cs` (place `app.UseResponseCompression()` after `UseForwardedHeaders` and before endpoints).
  - Create: `.claude/knowledge/decisions/007-runtime-async-otel-and-compression.md` (records `runtime-async=on` probe result, Task 2 native OTel measurement, and the Bearer-only no-cookie BREACH rationale for `EnableForHttps = true` per Q5).
- **Files NOT to touch:** `PatientBooking.Api/Features/**`, `PatientBooking.Api/Errors/Problems.cs`, `PatientBooking.Api.Infrastructure/**`, `Dockerfile`, `docker-compose.yml`.
- **Concrete invariants & constraints:**
  - Do not alter route paths, status codes, or JSON payload shapes.
  - Configure `ZstandardCompressionProvider` first in `options.Providers` alongside Brotli and Gzip (with `CompressionLevel.Fastest` or `Optimal` documented cleanly).
  - Verify middleware order: `UseExceptionHandler` -> `UseStatusCodePages` -> `UseForwardedHeaders` -> `UseResponseCompression` -> `UseRateLimiter` -> `UseHttpsRedirection` -> `UseAuthentication` -> `UseAuthorization` -> `MapApi` (confirm OpenAPI/Scalar endpoints sit cleanly in the pipeline).
  - LF line endings on all edited and created files.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api/PatientBooking.Api.csproj -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  ```

### Task 4: `[ShortCircuit]` `/health/live` & `/health/ready` Probes (Custom `IHealthCheck`)
- **Suggested tier:** `Gemini Helium (Medium)` implementer; `Gemini Neon (High)` reviews endpoint posture and OpenAPI exclusion.
- **Exact files to create or edit:**
  - Create: `PatientBooking.Api/Health/DatabaseReadinessHealthCheck.cs` (`IHealthCheck` calling `PatientBookingDbContext.Database.CanConnectAsync(ct)`).
  - Create: `PatientBooking.Api/Health/HealthEndpoints.cs` (maps `/health/live` and `/health/ready` with minimal JSON writer, `.ShortCircuit()`, `.AllowAnonymous()`, `.ExcludeFromDescription()`).
  - Edit: `PatientBooking.Api/ApiModule.cs` (register `AddHealthChecks().AddCheck<DatabaseReadinessHealthCheck>("database", tags: ["ready"])`).
  - Edit: `PatientBooking.Api/Program.cs` (call `app.MapHealthEndpoints()`).
- **Files NOT to touch:** `Directory.Packages.props` (per Q6: add zero new health-check packages), `PatientBooking.Api/Features/**`, `PatientBooking.Api.Infrastructure/Migrations/**`, `PatientBooking.Api.Common/**`.
- **Concrete invariants & constraints:**
  - `/health/live` filters out all checks (`Predicate = _ => false`), never touches SQL Server, and returns HTTP 200 JSON.
  - `/health/ready` runs only `"ready"`-tagged checks (`DatabaseReadinessHealthCheck`), returning HTTP 200 JSON when healthy and HTTP 503 JSON when unhealthy.
  - Both endpoints use `.ShortCircuit()`, `.AllowAnonymous()`, and `.ExcludeFromDescription()` so they bypass auth, rate limiting, and OpenAPI schema generation (operation count stays 39).
  - Do not leak exception messages or connection strings in the JSON health response body.
  - `get_endpoint_map` reports 0 unmarked auth routes.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.Api/PatientBooking.Api.csproj -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  ```

### Task 5: Security Hardening (HSTS, RFC 9457 401/403/404, Fail-Closed CORS, `App:PublicBaseUrl`) *(RISK LIST)*
- **Suggested tier:** `Gemini Helium (High)` implementer -> `Gemini Helium (Low)` dedicated re-check -> `Gemini Helium (Medium)` quality review -> **cross-agent `GPT-6.3 Astra (xhigh)`** via `codex exec` (`Gemini Neon (High)` fallback) per `/subagent-model-tiers`.
- **Exact files to create or edit:**
  - Create: `PatientBooking.Api.Common/Models/Config/CorsSettings.cs` (`Cors:AllowedOrigins`).
  - Create: `PatientBooking.Api.Common/Models/Config/AppUrlSettings.cs` (`App:PublicBaseUrl`).
  - Edit: `PatientBooking.Api/Errors/Problems.cs` (extend `UseStatusCodePages` handler via `IProblemDetailsService` to write RFC 9457 `ProblemDetails` on empty 401, 403, 404, and 415 responses, preserving `WWW-Authenticate` and `Allow`; never add bare plain-text `UseStatusCodePages()`).
  - Edit: `PatientBooking.Api/Identity/HttpContextCurrentUser.cs` (return configured `App:PublicBaseUrl` trimmed of trailing slash when set; fall back to `Request.Scheme + Request.Host` only in Development).
  - Edit: `PatientBooking.Api/ApiModule.cs` (bind/validate `CorsSettings` and `AppUrlSettings`, register fail-closed CORS policy).
  - Edit: `PatientBooking.Api/Program.cs` (add `if (!app.Environment.IsDevelopment()) { app.UseHsts(); }`, `app.UseCors(...)`, and ensure `--migrate` mode does not fail on `App:PublicBaseUrl` if `migrator` does not serve HTTP, OR wire `App__PublicBaseUrl` cleanly and verify `--migrate` startup).
  - Edit: `PatientBooking.Api/appsettings.json` (add empty non-secret `"Cors": { "AllowedOrigins": [] }` and `"App": { "PublicBaseUrl": "" }` defaults).
  - Edit: `docker-compose.yml` (add `App__PublicBaseUrl: ${PUBLIC_BASE_URL}` to `api` service; keep every Dokploy invariant untouched).
- **Files NOT to touch:** `PatientBooking.Api.Infrastructure/Migrations/**`, `PatientBooking.Api.Infrastructure/Security/PersonalDataProtector.cs`, `PatientBooking.Api/Features/**`, `Dockerfile`.
- **Concrete invariants & constraints:**
  - Empty `Cors:AllowedOrigins` denies all cross-origin requests (never `AllowAnyOrigin()`); populated `Cors:AllowedOrigins` allows only exact configured origins with `AllowAnyMethod()` and `AllowAnyHeader()`, never `AllowCredentials()` (Bearer-only API).
  - Outside Development, missing or non-absolute `App:PublicBaseUrl` fails fast at API startup (unless `--migrate` CLI mode is running, so `migrator` in `docker-compose.yml` keeps working with its existing env vars).
  - Empty framework 401/403/404 responses return `application/problem+json` with matching status code while keeping `WWW-Authenticate` (401) and `Allow` (405) intact; `Problems.StatusCodeFor` keeps zero discard arms over `AppError`.
  - Zero real secrets in any config file or `docker-compose.yml`.
  - If any existing test strictly asserted an empty 401/403 body, report it explicitly (`DONE_WITH_CONCERNS`) and update only that body assertion after Neon approves.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  ```

### Task 6: Self-Contained CI Test Fixture & Lesson 19 SQL-Outage Flake Fix
- **Suggested tier:** `Gemini Helium (Medium)` implementer; `Gemini Neon (High)` reviews root-cause fix for Lesson 19.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api.Tests/Infrastructure/BookingEndpointTestFixture.cs` (inject ephemeral random in-memory `JwtSettings:Key`, `LookupProtection:Key`, and dummy test-only config for any other `ValidateOnStart` options per Q8, removing dependency on machine `dotnet user-secrets`).
  - Edit: `PatientBooking.Api.Tests/Infrastructure/MessagingTestFixture.cs` (fix Lesson 19 SqlClient pool blocking period flake, e.g., `PoolBlockingPeriod=NeverBlock` on the test connection string and/or `SqlConnection.ClearAllPools()` when the container restarts, per Q10).
- **Files NOT to touch:** `PatientBooking.Api.Tests/EmailDeliveryConsumerTests.cs` (never weaken any assertion!), `PatientBooking.Api/Program.cs`, `PatientBooking.Api/appsettings.json`.
- **Concrete invariants & constraints:**
  - `BookingEndpointTestFixture` generates cryptographically valid ephemeral keys in memory (32+ bytes Base64) at fixture init; zero hardcoded production credentials and zero reliance on local `user-secrets`.
  - `EmailDeliveryConsumerTests.HandleDeliveryAsync_SqlServerUnavailableThenRecovers_AllMessagesEventuallyProcessed` keeps every existing assertion unchanged and passes 3 consecutive isolated runs.
  - Preserve `BookingProjectionTests` real Data Protection ciphertext verification.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  1..3 | ForEach-Object {
    dotnet test PatientBooking.App.slnx -- --filter-method "*HandleDeliveryAsync_SqlServerUnavailableThenRecovers*"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  }
  dotnet test PatientBooking.App.slnx
  ```

### Task 7: Full Feature-Group HTTP Integration Tests
- **Suggested tier:** `Gemini Helium (Medium)` implementer (sequential on `Workspace: "inherit"`); `Gemini Helium (Low)` re-check + `Gemini Helium (Medium)` quality review + fresh `Gemini Neon (High)` review (exceeds 5 files / 150 lines).
- **Exact files to create or edit:**
  - Edit: `PatientBooking.Api.Tests/Infrastructure/BookingEndpointTestFixture.cs` (add reusable admin and employee sign-in helpers if absent).
  - Create: `PatientBooking.Api.Tests/HealthAndOpenApiEndpointTests.cs` (`/health/live` 200, `/health/ready` 200 bypassing auth, `/openapi/v1.json` returns `"openapi": "3.2.0"` with 39 operations, `Accept-Encoding: zstd` returns `Content-Encoding: zstd`).
  - Create: `PatientBooking.Api.Tests/ClinicEndpointTests.cs` (anonymous GET, admin POST/PUT/DELETE, 401/403 RFC 9457 `ProblemDetails` checks).
  - Create: `PatientBooking.Api.Tests/EmployeeEndpointTests.cs` (admin CRUD + 401/403 RFC 9457 `ProblemDetails` checks).
  - Create: `PatientBooking.Api.Tests/ClinicBookingEndpointTests.cs` (signs in as a real Employee to permanently cover `AdminOrEmployeeAuthorizationHandler`: own-clinic 200, unassigned-clinic 403 `ProblemDetails`, soft-deleted employee 403, plus staff booking creation/cancellation).
  - Create: `PatientBooking.Api.Tests/AuthPipelineEndpointTests.cs` (invalid binding / malformed JSON 400 `ProblemDetails` with `code: validation-failed`, `App:PublicBaseUrl` link origin behavior, CORS allow/deny headers; verify `RefreshTokenSessionCapEndpointTests` already covers refresh session cap and extend only if a gap exists).
- **Files NOT to touch:** Any production file under `PatientBooking.Api*/**` (if a test uncovers a real production bug, stop with `DONE_WITH_CONCERNS` so Neon diagnoses before editing production code).
- **Concrete invariants & constraints:**
  - Reuse `BookingEndpointCollection` (sequential Testcontainers fixture, real JWT + Data Protection + SQL Server).
  - Propagate `CancellationToken` (`TestContext.Current.CancellationToken` per xUnit v3).
  - Zero warnings under `TreatWarningsAsErrors=true`; LF line endings on all new files.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  ```

### Task 8: CI Workflow & Local Docker Build Verification
- **Suggested tier:** `Gemini Helium (Low)` implementer; `Gemini Neon (High)` reviews `.github/workflows/ci-cd.yml` diff.
- **Exact files to create or edit:**
  - Edit: `.github/workflows/ci-cd.yml` (add `dotnet format PatientBooking.App.slnx --verify-no-changes`, keep `dotnet build PatientBooking.App.slnx -c Release --no-restore`, add `dotnet test PatientBooking.App.slnx -c Release --no-build`, keep unpushed Docker buildx step).
- **Files NOT to touch:** `Dockerfile`, `.dockerignore` (must keep recursive `**/bin/` and `**/obj/`), `docker-compose.yml`.
- **Concrete invariants & constraints:**
  - Zero secrets or tokens added to `.github/workflows/ci-cd.yml`.
  - Keep `permissions: contents: read`.
  - Verify local `docker build -t patientbooking-api:verify .` passes with host `bin`/`obj` present (guarding against `NETSDK1064`), and verify `docker-compose.yml` parses cleanly via `docker compose config`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  docker build -t patientbooking-api:verify .
  $env:MSSQL_SA_PASSWORD='dummy'; $env:JWT_SETTINGS_KEY='dummy'; $env:LOOKUP_PROTECTION_KEY='dummy'; $env:EMAIL_SETTINGS_SMTP_HOST='localhost'; $env:EMAIL_SETTINGS_SMTP_PORT='2525'; $env:EMAIL_SETTINGS_USERNAME='u'; $env:EMAIL_SETTINGS_PASSWORD='p'; $env:GOOGLE_CLIENT_ID='g'; $env:RABBITMQ_USER='u'; $env:RABBITMQ_PASSWORD='p'; $env:PUBLIC_BASE_URL='https://api.example.test'
  docker compose -f docker-compose.yml config --quiet
  ```

### Task 9: Full Phase 6 Verification Gate, Live Smoke & Close-Out Docs
- **Suggested tier:** `Gemini Helium (Low)` for gate commands; `Gemini Helium (Medium)` for doc updates; `Gemini Neon (High)` final verification and Phase 7 prompt handoff.
- **Exact files to create or edit:**
  - Edit: `docs/net11-modernization-handoff.md` (Phase 6 row, updated test floor, new lessons; edit only Phase 6 lines).
  - Edit: `docs/net11-modernization/phase-6.md` (fill Completed Implementation & Empirical Results).
  - Edit: `docs/deployment.md` (document `PUBLIC_BASE_URL` and optional `CORS_ALLOWED_ORIGIN_0` in Dokploy Environment tab; confirm `PatientBooking.Api.Infrastructure` migration path is accurate).
  - Edit (only where Phase 6 changed documented behavior): `AGENTS.md`, `.claude/rules/`, `.claude/skills/`, `.agents/skills/` (keep `.claude/skills/` and `.agents/skills/` byte-identical).
- **Files NOT to touch:** `docs/net11-modernization/phase-1.md` through `phase-5.md`, `docs/net11-modernization/phase-7.md`, `.claude/settings.local.json`.
- **Concrete invariants & constraints:**
  - Run every Phase 6 Verification Gate check on the final working tree and report measured outputs:
    1. `dotnet build PatientBooking.App.slnx -c Release` -> 0 warnings / 0 errors.
    2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit 0.
    3. `dotnet test PatientBooking.App.slnx` -> all passing (report MTP `total`, `failed`, `succeeded`).
    4. Roslyn MCP: `get_endpoint_map` (39 `minimal-api` routes + health probes `.AllowAnonymous()`, 0 unmarked, 0 controllers), `detect_antipatterns` (0 high, 0 AP009, medium <= 11), `get_nuget_packages` (0 unused), `get_diagnostics` (only Lesson 22 C# 15 parse artifacts).
    5. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no model changes.
    6. `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` -> none.
    7. Live smoke: diff `/openapi/v1.json` against Task 1's saved snapshot (explain or remove every change), verify `/health/live`, `/health/ready`, `Content-Encoding: zstd`, HSTS posture, then stop `PatientBooking.Api.exe`.
    8. Zero discard arms over `AppError`/`Outcome`, 0 CRLF bytes in all modified/new files, and `.claude/skills/` == `.agents/skills/` (0 diffs).
  - End the session output with a ready-to-paste 5-part Phase 7 prompt referencing `AGENTS.md`, `docs/net11-modernization-handoff.md`, `docs/net11-modernization/phase-7.md`, and `docs/net11-modernization/phase-7-tasks.md`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  dotnet tool restore
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  ```
