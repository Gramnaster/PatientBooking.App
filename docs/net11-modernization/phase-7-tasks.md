# Phase 7 Execution Plan: Aspire 17 Orchestration, ServiceDefaults & Dokploy Compose Cutover

Companion to [phase-7.md](phase-7.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Execution mode: task-by-task under `/subagent-model-tiers` (Claude Code: **Sonnet 5.5 (`medium`)** main session with **Opus 5.5 Advisor** (`advisorModel: "opus"`) orchestrates, reviews, and owns final verdicts; **Haiku 5.5 (`low`)** runs bounded lookups, batched gate commands, and mechanical edits; **Sonnet 5.5** (`low`/`medium`/`high`) writes scoped code/tests and runs routine quality reviews; cross-agent `xhigh` second reads use **GPT-6.3 Astra (`xhigh`)** via `codex exec` or **Gemini Neon (`xhigh`)** via `agy`, falling back to a fresh **Opus 5.5 (`high`)** subagent). Disable unused MCP servers (browser, Figma, Cloudflare) before starting this backend-only session to cut the ~70k subagent cold-start floor and keep Haiku below its 100k input-token price cliff.

## Settled Decisions (Grilling Rounds 1 & 2, 2026-12-19)

| # | Decision | Resolution |
|---|---|---|
| Q1 | Phase scope | Phase 7 runs after Phase 6 is committed on `master`. |
| Q2 | `AddDotnetProject` vs `AddProject` | Probe `AddDotnetProject` (`Aspire.Hosting.Dotnet`) first with paired `#pragma warning disable ASPIREDOTNETPROJECT001` and `.PublishAsDockerFile()` / `WithDockerfile(...)` keeping our custom `Dockerfile`. Fall back to `AddProject<Projects.PatientBooking_Api>` only if the installed Aspire 17 `Aspire.Hosting.Docker` package blocks our Compose customization. Record the measured result in ADR `008`. |
| Q3 | Dokploy image build vs GHCR registry | Keep Dokploy building directly from the repo `Dockerfile` (preserving `/app/keys` mode 700 and zero registry credentials). Configure `PublishAsDockerComposeService` / `ConfigureComposeFile` so `aspire publish` emits `build: { context: ., dockerfile: Dockerfile }` for both `api` and `migrator` instead of `${API_IMAGE}`. |
| Q11 | Aspire CLI install & Compose cutover gates | (1) If `aspire` CLI is not on `PATH` at Task 1, stop with the exact install command and wait for JP's confirmation. (2) Publish to `aspire-output/` first and stop for JP's approval on the exact diff against root `docker-compose.yml` before overwriting it. (3) Keep `docker/dev.compose.yaml` until `aspire run` / `aspire start` passes end-to-end and JP approves retiring it. |

## Global Invariants (Every Task)
- **Git boundary (overrides `plan-loop.md` feature-branch note):** Stay directly on `master`. Create no branches. Do NOT run `git commit`, `git push`, `git stash`, or `git reset`.
- **Line endings:** LF everywhere (Lesson 20). Never write CRLF.
- **Compiler bar:** `0 warnings / 0 errors` under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, and `<Features>runtime-async=on</Features>`.
- **Windows CLI:** Set `$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'`. Always run `aspire stop` after local smoke runs so no process locks build outputs.
- **Diagnostics & tooling authority:** `cwm-roslyn-navigator` `0.15.0` cannot parse C# 15 `union`/`closed` (Lesson 22), so `dotnet build` is the diagnostics authority. Wait for `get_workspace_status` (`Reloading: false`) after any `.csproj` or `Directory.Build.props` edit, and verify health probes by live HTTP request because `get_endpoint_map` does not list `MapHealthChecks` routes (Lesson 48). Format new C# files that trip `CURB0001` with `dotnet "$env:USERPROFILE\.nuget\packages\curb\0.7.2\tools\net10.0\curb.dll" format <file>` (Lesson 49).
- **Haiku accuracy & cost discipline:** Always pass both `model` and `effort` explicitly on every `Agent` call. Every Haiku command runner must redirect build/test/gate output to a scratch file, extract exact summary lines (including MTP `total`, `failed`, `succeeded`, and duration), and report only directly measured results. Batch multi-command gates into one Haiku call, and run the Haiku re-check **once after review fixes land** (never in parallel with pre-fix reviews).
- **Operational & Dokploy invariants (NON-NEGOTIABLE):**
  - Manual `--migrate` mode preserved (never auto-migrate at API startup; `ValidateOnStart` stays skipped in `--migrate` mode per Lesson 45).
  - `EmailOutboxMessage` -> `email-delivery` RabbitMQ quorum queue pipeline preserved; `api` starts even while RabbitMQ is unhealthy (`rabbitmq: condition: service_started`, NOT `service_healthy`).
  - Data Protection purpose `"PatientBooking.Api.Domain.Security.PersonalDataProtector"`, app name `"PatientBooking.Api"`, and named VPS volume `api-keys:/app/keys` (mode 700 via `Dockerfile`) preserved without renaming.
  - Phase 6 runtime, security, and test invariants preserved: HSTS after `UseForwardedHeaders` (Lesson 43), RFC 9457 empty 401/403/404/415 via `TryWriteAsync` (Lesson 44), fail-closed `Cors:AllowedOrigins`, `App:PublicBaseUrl` (`PUBLIC_BASE_URL` required https origin outside Development), zstd/Brotli/Gzip (`EnableForHttps = true`, ADR 007), `.ShortCircuit()` `/health/live` & `/health/ready`, self-contained test fixtures without user secrets (Lesson 46), and `PoolBlockingPeriod=NeverBlock` in `MessagingTestFixture` (Lesson 47).
  - External `dokploy-network` attached to `api` alongside `default`; SQL Server (`1433`) and AMQP (`5672`) unpublished; RabbitMQ management UI loopback-only (`127.0.0.1:15672:15672`); named volumes `sqlserver-data`, `rabbitmq-data`, and bind mount `./Logs:/app/Logs`.
  - Every secret/credential emitted as `${ENV_VAR}` matching Dokploy's Environment tab (including `PUBLIC_BASE_URL` from Phase 6); zero literal secrets in generated YAML or `.env`.
  - Repo `.claude/skills/` and `.agents/skills/` stay byte-identical with zero duplicate Aspire skills copied into the repo (Aspire skills live globally).
- **Stop rule:** Stop after 3 failed tries at one problem and report to JP. Keep total cross-agent `xhigh` calls (`codex exec` + `agy` combined) within the 6-call session cap.

---

## Numbered Tasks

### Task 1: Preconditions, Aspire 17 CLI Checkpoint & API/Package Probe *(APPROVAL GATE)*
- **Suggested tier:** `Haiku 5.5` (`model: "haiku"`, `effort: "low"`, `general-purpose`) for batched environment, baseline test/OpenAPI/health capture, and NuGet checks (redirect output to scratch files and extract exact summary lines); main session (`Sonnet 5.5 (medium)` + `Opus Advisor`) captures navigator baselines and reviews compatibility findings.
- **Exact files to create or edit:** None (strictly read-only probe).
- **Files NOT to touch:** Entire repository.
- **Concrete invariants & constraints:**
  - Confirm Phase 6 is committed on `master`, `git status --short` is clean (apart from `.claude/settings.local.json`), Docker Desktop >= 28.0.0 is running, and baseline `dotnet test PatientBooking.App.slnx` passes (`>= 144` tests, MTP summary).
  - Capture `/openapi/v1.json` (save SHA-256 and stop `PatientBooking.Api.exe` immediately after), verify live `/health/live` and `/health/ready`, and capture navigator baselines (`get_endpoint_map`, `detect_antipatterns` after `get_workspace_status` reports `Reloading: false`).
  - Check `aspire --version` and `aspire doctor`. If `aspire` is not installed (per Q11), **STOP**, give JP the exact official Aspire 17 CLI install command, and wait for confirmation before continuing.
  - Use `aspire docs search` / `aspire docs api search --language csharp` and NuGet checks to confirm exact Aspire 17 package versions (`Aspire.AppHost.Sdk`, `Aspire.Hosting.Dotnet`, `Aspire.Hosting.SqlServer`, `Aspire.Hosting.RabbitMQ`, `Aspire.Hosting.Docker`, `Microsoft.Extensions.ServiceDiscovery`, `Microsoft.Extensions.Http.Resilience`) and exact C# APIs for `AddDotnetProject`, `PublishAsDockerFile`, `AddDockerComposeEnvironment`, `ConfigureComposeFile`, and `PublishAsDockerComposeService`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  aspire --version
  aspire doctor
  dotnet test PatientBooking.App.slnx
  ```

### Task 2: Add `PatientBooking.ServiceDefaults`
- **Suggested tier:** `Sonnet 5.5` (`model: "sonnet"`, `effort: "medium"`) implementer (runs Release build and format only, leaving full test suite for the post-fix re-check) -> parallel reviews first: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review (add cross-agent `Gemini Neon (xhigh)` via `agy` temp-file handoff or `GPT-6.3 Astra (xhigh)` via `codex exec` if diff exceeds 5 files or 150 lines; `Opus 5.5 (high)` fallback) -> fix loop in the warm coder via `SendMessage` -> single post-fix `Haiku 5.5` (`low`) batch re-check (Release build, format, full `dotnet test`). Main session (+ `Opus Advisor`) approves OTel/Serilog/health consolidation.
- **Exact files to create or edit:**
  - Create: `PatientBooking.ServiceDefaults/PatientBooking.ServiceDefaults.csproj` (inherits `Directory.Build.props`; zero repeated TFM/LangVersion/analyzers; version-less `<PackageReference>`s).
  - Create: `PatientBooking.ServiceDefaults/Extensions.cs` (`AddServiceDefaults`, `ConfigureOpenTelemetry`, `AddDefaultHealthChecks`, `MapDefaultEndpoints` with `[ShortCircuit]` `/health/live` + `/health/ready`, `AddServiceDiscovery`, `ConfigureHttpClientDefaults` standard resilience).
  - Edit: `Directory.Packages.props` (centrally pin verified ServiceDefaults/OTel/resilience packages).
  - Edit: `PatientBooking.App.slnx` (register `PatientBooking.ServiceDefaults`).
  - Edit: `PatientBooking.Api/PatientBooking.Api.csproj` (reference `PatientBooking.ServiceDefaults`; remove any packages cleanly consolidated into `ServiceDefaults`).
  - Edit: `PatientBooking.Api/Program.cs`, `PatientBooking.Api/ApiModule.cs`, and `PatientBooking.Api/Health/HealthEndpoints.cs` (wire `builder.AddServiceDefaults()` and `app.MapDefaultEndpoints()` without duplicating Phase 6's OTel or health registrations).
- **Files NOT to touch:** `PatientBooking.Api.Common/**`, `PatientBooking.Api.Domain/**`, `PatientBooking.Api.Application/**`, `PatientBooking.Api.Infrastructure/**`, `PatientBooking.Api/Features/**`, `docker-compose.yml`, `Dockerfile`.
- **Concrete invariants & constraints:**
  - Inward core layering stays strictly clean (`Common <- Domain <- Application <- Infrastructure <- Api`; `Api -> ServiceDefaults`).
  - Preserve Phase 6's native `Microsoft.AspNetCore` tracing and 9 built-in ASP.NET Core meters (ADR 007), custom `DatabaseReadinessHealthCheck` (`CanConnectAsync`), `.ShortCircuit().AllowAnonymous().ExcludeFromDescription()` `/health/live` + `/health/ready` JSON contract, Serilog span enrichment, and `--migrate` early exit (skipping `ValidateOnStart`, Lesson 45).
  - Zero unused NuGet packages (`get_nuget_packages`) and zero vulnerable packages.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  ```

### Task 3: Add `PatientBooking.AppHost` (`AddDotnetProject` Probe + Local Resource Graph)
- **Suggested tier:** `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`) implementer (runs Release build and format only) -> parallel reviews first: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review (+ cross-agent `Gemini Neon (xhigh)` via `agy` if >5 files or >150 lines; `Opus 5.5 (high)` fallback) -> fix loop in the warm coder via `SendMessage` -> post-fix `Haiku 5.5` (`low`) build/format re-check. Main session (+ `Opus Advisor`) reviews the `AddDotnetProject` vs `AddProject` probe outcome and ADR `008`.
- **Exact files to create or edit:**
  - Create: `PatientBooking.AppHost/PatientBooking.AppHost.csproj` (inherits `Directory.Build.props`; central package versions).
  - Create: `PatientBooking.AppHost/AppHost.cs` (or `Program.cs` matching Aspire 17 template) modeling:
    - `sqlserver`: `mcr.microsoft.com/mssql/server:2022-latest`, persistent `sqlserver-data` volume, secret SA password parameter, readiness check.
    - `rabbitmq`: pinned `rabbitmq:4.3.4-management-alpine` (matching `MessagingTestFixture.cs`), persistent `rabbitmq-data` volume, parameterized user/password, management plugin.
    - `smtp4dev`: `rnwood/smtp4dev`, guarded by `builder.ExecutionContext.IsRunMode` only, mapped to `EmailSettings__SmtpHost` / `EmailSettings__SmtpPort` locally.
    - `api`: wired via `AddDotnetProject` (with paired `#pragma warning disable ASPIREDOTNETPROJECT001` / `restore` per Q2; fall back to `AddProject<Projects.PatientBooking_Api>` only if Compose publishing probe fails), `.WaitFor(sqlServer)` (never waiting for RabbitMQ health), wired env parameters matching `Program.cs` validation (including `App__PublicBaseUrl`).
    - `migrator`: manual explicit-start locally (never runs automatically on `aspire run` / `aspire start`), executing `dotnet PatientBooking.Api.dll --migrate`.
  - Create: `PatientBooking.AppHost/Properties/launchSettings.json` (if required by Aspire 17).
  - Edit: `Directory.Packages.props` and `PatientBooking.App.slnx`.
  - Create: `.claude/knowledge/decisions/008-aspire17-apphost-and-dokploy-compose.md` (records `AddDotnetProject` vs `AddProject` measured outcome and Dokploy `Dockerfile` build strategy).
- **Files NOT to touch:** `PatientBooking.Api/Features/**`, `PatientBooking.Api.Infrastructure/Migrations/**`, root `docker-compose.yml`, `docker/dev.compose.yaml`, `Dockerfile`.
- **Concrete invariants & constraints:**
  - Zero hardcoded secrets in `AppHost` or `launchSettings.json` (use `AddParameter(..., secret: true)` and user-secrets for local dev).
  - Never auto-migrate at startup.
  - Builds at 0 warnings / 0 errors with `<Features>runtime-async=on</Features>` and `AnalysisMode=All`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  ```

### Task 4: Local Aspire Orchestration & End-to-End Trace Smoke Verification
- **Suggested tier:** `Sonnet 5.5` (`model: "sonnet"`, `effort: "medium"`, loading `aspire-orchestration` and `aspire-monitoring` skills; reuse the warm Task 3 coder via `SendMessage` only if its context is well under `~140k`, otherwise start fresh).
- **Exact files to create or edit:**
  - Edit (ONLY if live smoke uncovers an AppHost wiring/env gap): `PatientBooking.AppHost/AppHost.cs`.
- **Files NOT to touch:** Root `docker-compose.yml`, `docker/dev.compose.yaml`, `PatientBooking.Api.Domain/**`, `PatientBooking.Api.Infrastructure/Migrations/**`.
- **Concrete invariants & constraints:**
  - Start via `aspire start --non-interactive --isolated`, wait via `aspire wait`, inspect via `aspire describe --format Json --non-interactive` and `aspire otel traces` / `aspire logs`.
  - Verify Aspire Dashboard boots, `sqlserver`, `rabbitmq`, `smtp4dev`, and `api` reach running/healthy state, `/health/live` and `/health/ready` return `200`, and a real booking request emits a correlated trace across HTTP -> SQL Server -> `EmailOutboxDispatcher` -> RabbitMQ -> `EmailDeliveryConsumer` -> `smtp4dev`.
  - Run `aspire stop` cleanly before finishing the task so zero processes lock build outputs.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  aspire start --non-interactive --isolated --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj
  aspire wait api --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --non-interactive
  aspire describe --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --format Json --non-interactive
  aspire stop --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj --non-interactive
  ```

### Task 5: `Aspire.Hosting.Docker` Publishing & Dokploy Parity Preview *(RISK LIST + APPROVAL GATE)*
- **Suggested tier:** Fresh `Sonnet 5.5` (`model: "sonnet"`, `effort: "high"`) implementer (runs Release build, format, `aspire publish`, and `docker compose config` only; skips full test suite) -> **parallel reviews first**: inline spec check + fresh `Sonnet 5.5` (`medium`) quality review + **cross-agent `GPT-6.3 Astra (xhigh)`** second read via `codex exec` (or `Gemini Neon (xhigh)` via `agy` temp-file handoff if the combined diff is wide; fresh `Opus 5.5 (high)` fallback) comparing `aspire-output/docker-compose.yaml` against root `docker-compose.yml` -> fix loop in the warm Task 5 coder via `SendMessage` (inline fix-diff check) -> **dedicated post-fix `Haiku 5.5` (`low`) re-check once after all review fixes land** (Release build, format, `aspire publish`, `docker compose config`, LF check, and secret scan). Main session (+ `Opus Advisor`) signs off before presenting the diff to JP.
- **Exact files to create or edit:**
  - Edit: `PatientBooking.AppHost/PatientBooking.AppHost.csproj`, `Directory.Packages.props`, `PatientBooking.AppHost/AppHost.cs` (add `Aspire.Hosting.Docker`, `AddDockerComposeEnvironment`, `ConfigureComposeFile`, `PublishAsDockerComposeService`, `PublishAsDockerFile` / `WithDockerfile` per Q2 & Q3).
  - Output preview (scratch, untracked): `aspire-output/docker-compose.yaml` and `aspire-output/.env`.
- **Files NOT to touch:** Root `docker-compose.yml` (DO NOT overwrite before JP approves!), `docker/dev.compose.yaml`, `Dockerfile`.
- **Concrete invariants & constraints:**
  - Generated `aspire-output/docker-compose.yaml` MUST preserve every invariant of current root `docker-compose.yml`:
    1. `api` and `migrator` emit `build: { context: ., dockerfile: Dockerfile }` (per Q3, no `${API_IMAGE}` placeholder, preserving `/app/keys` mode 700).
    2. External `dokploy-network` attached to `api` alongside `default`.
    3. Named volumes `api-keys:/app/keys`, `sqlserver-data:/var/opt/mssql`, `rabbitmq-data:/var/lib/rabbitmq`, plus `./Logs:/app/Logs`.
    4. No host ports on SQL Server (`1433`) or AMQP (`5672`); RabbitMQ management UI bound loopback-only (`127.0.0.1:15672:15672`).
    5. `api` depends on `sqlserver` (`condition: service_healthy`) and `rabbitmq` (`condition: service_started`).
    6. `migrator` under `profiles: ["tools"]` running `dotnet PatientBooking.Api.dll --migrate`.
    7. Every credential and setting emitted as `${ENV_VAR}` matching Dokploy's Environment tab (`MSSQL_SA_PASSWORD`, `JWT_SETTINGS_KEY`, `LOOKUP_PROTECTION_KEY`, `EMAIL_SETTINGS_*`, `GOOGLE_CLIENT_ID`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `ADMIN_SEED_*`, `PUBLIC_BASE_URL`); zero literal secrets; `smtp4dev` omitted in publish mode.
  - **APPROVAL STOP (per Q11):** Present the exact diff between `aspire-output/docker-compose.yaml` and root `docker-compose.yml` (plus any Dokploy Environment/Domain notes and rollback steps) and wait for JP's explicit approval before Task 6.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  aspire publish --apphost PatientBooking.AppHost/PatientBooking.AppHost.csproj -o aspire-output --non-interactive
  $env:MSSQL_SA_PASSWORD='dummy'; $env:JWT_SETTINGS_KEY='dummy'; $env:LOOKUP_PROTECTION_KEY='dummy'; $env:EMAIL_SETTINGS_SMTP_HOST='localhost'; $env:EMAIL_SETTINGS_SMTP_PORT='2525'; $env:EMAIL_SETTINGS_USERNAME='u'; $env:EMAIL_SETTINGS_PASSWORD='p'; $env:GOOGLE_CLIENT_ID='g'; $env:RABBITMQ_USER='u'; $env:RABBITMQ_PASSWORD='p'; $env:PUBLIC_BASE_URL='https://api.example.test'
  docker compose -f aspire-output/docker-compose.yaml config --quiet
  ```

### Task 6: Approved Dokploy Compose Cutover & `docker/dev.compose.yaml` Disposition
- **Suggested tier:** `Haiku 5.5` (`model: "haiku"`, `effort: "low"`, `general-purpose`) mechanical cutover + verification (runs ONLY after JP approves Task 5's diff; returns full `git diff` and measured command tails); main session (`Sonnet 5.5 (medium)` + `Opus Advisor`) inspects the final diff and build outputs.
- **Exact files to create or edit:**
  - Edit: `docker-compose.yml` (updated from the approved `aspire publish` output, LF endings).
  - Edit: `.gitignore` (ensure `aspire-output/` and generated `.env.*` stay ignored).
  - Delete or mark legacy (ONLY per JP's explicit Task 5/Q11 approval): `docker/dev.compose.yaml`.
- **Files NOT to touch:** `Dockerfile`, `PatientBooking.Api/Program.cs`, `PatientBooking.Api.Infrastructure/Migrations/**`.
- **Concrete invariants & constraints:**
  - Zero literal secrets in `docker-compose.yml`; zero `aspire-output/.env*` files left tracked.
  - `docker compose -f docker-compose.yml config --quiet`, `docker build -t patientbooking-api:verify .`, and `dotnet PatientBooking.Api.dll --migrate` in Production without `App:PublicBaseUrl` (Lesson 45) pass cleanly.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  $env:MSSQL_SA_PASSWORD='dummy'; $env:JWT_SETTINGS_KEY='dummy'; $env:LOOKUP_PROTECTION_KEY='dummy'; $env:EMAIL_SETTINGS_SMTP_HOST='localhost'; $env:EMAIL_SETTINGS_SMTP_PORT='2525'; $env:EMAIL_SETTINGS_USERNAME='u'; $env:EMAIL_SETTINGS_PASSWORD='p'; $env:GOOGLE_CLIENT_ID='g'; $env:RABBITMQ_USER='u'; $env:RABBITMQ_PASSWORD='p'; $env:PUBLIC_BASE_URL='https://api.example.test'
  docker compose -f docker-compose.yml config --quiet
  docker build -t patientbooking-api:verify .
  ```

### Task 7: CI Integration & Global Aspire Agent Wiring Check
- **Suggested tier:** Main session (`Sonnet 5.5 (medium)`) inline edit if `<= 2` files / `<= 50` lines (otherwise `Sonnet 5.5 (medium)` implementer + inline review), followed by a batched `Haiku 5.5` (`low`) verification call (`aspire doctor`, `dotnet format --verify-no-changes`, `.claude/skills/` vs `.agents/skills/` byte-parity check).
- **Exact files to create or edit:**
  - Edit: `.github/workflows/ci-cd.yml` (verify `PatientBooking.AppHost` and `PatientBooking.ServiceDefaults` build/format/test cleanly in CI; optionally check `aspire publish` drift if Aspire CLI is installed cleanly on `ubuntu-latest`).
- **Files NOT to touch:** `.claude/skills/**`, `.agents/skills/**` (Aspire skills are already installed globally; do NOT copy duplicate Aspire skills into the repo).
- **Concrete invariants & constraints:**
  - `aspire doctor` clean; if optional `--mcp` live-runtime wiring is configured, keep `.claude/skills/` and `.agents/skills/` strictly byte-identical with zero new repo skill files.
  - Zero secrets added to `.github/workflows/ci-cd.yml`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  aspire doctor
  dotnet format PatientBooking.App.slnx --verify-no-changes
  ```
  Plus byte-for-byte parity check between `.claude/skills/` and `.agents/skills/`.

### Task 8: Final Initiative Verification Gate & Close-Out Docs
- **Suggested tier:** Main session (`Sonnet 5.5 (medium)` + `Opus Advisor`) writes the close-out doc updates inline (or delegates large doc drafting to `Sonnet 5.5 (medium)`), runs one batched `Haiku 5.5` (`low`) final gate call (redirecting outputs to scratch files and extracting exact MTP `total`/`failed`/`succeeded` counts), runs navigator checks after `get_workspace_status` confirms `Reloading: false`, and checks the final verdict and cumulative report with `Opus Advisor`.
- **Exact files to create or edit:**
  - Edit: `docs/net11-modernization-handoff.md` (mark all 7 phases `DONE`, add Phase 7 headline result, new lessons, and cumulative Pre-Phase-1 `8815d6c` vs Final metrics).
  - Edit: `docs/net11-modernization/phase-7.md` (fill Completed Implementation & Empirical Results).
  - Edit: `AGENTS.md`, `.claude/rules/architecture.md`, `.claude/knowledge/aspnet-dokploy-deployment.md`, `docs/deployment.md` (document 7-project layout, `aspire start`/`aspire run` local workflow, `aspire publish` workflow, and Dokploy cutover/rollback steps).
- **Files NOT to touch:** `docs/net11-modernization/phase-1.md` through `phase-6.md`, `.claude/settings.local.json`.
- **Concrete invariants & constraints:**
  - Every Final Initiative Verification Gate check passes on the final working tree:
    1. `dotnet build PatientBooking.App.slnx -c Release` -> 0 warnings / 0 errors with `runtime-async=on`.
    2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit 0.
    3. `dotnet test PatientBooking.App.slnx` -> `>= 144` tests green (MTP `total`/`failed`/`succeeded` summary reported).
    4. Roslyn MCP (after `get_workspace_status` confirms `Reloading: false`): `get_project_graph` (clean inward 5-layer core + `Api -> ServiceDefaults` + `AppHost -> Api`), `get_endpoint_map` (39 `minimal-api` routes, 0 unmarked, 0 controllers; `MapHealthChecks` routes are not listed by `get_endpoint_map` per Lesson 48, so verify `/health/live` and `/health/ready` via live HTTP requests and confirm `.ShortCircuit().AllowAnonymous().ExcludeFromDescription()` in source), `detect_antipatterns` (0 high, 0 AP009, medium <= 11), `get_nuget_packages` (0 unused), `get_diagnostics` (only Lesson 22 C# 15 parse artifacts, none in Phase 7 files).
    5. Live OpenAPI diff against the Task 1 baseline snapshot: `3.2.0`, 39 operations, zero `/health` paths (explain or remove every difference); stop `PatientBooking.Api.exe` immediately after.
    6. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no model changes.
    7. `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` -> none.
    8. `docker compose -f docker-compose.yml config --quiet` and `docker build -t patientbooking-api:verify .` pass; `--migrate` entrypoint verified without `App:PublicBaseUrl`; all local Aspire and `PatientBooking.Api.exe` processes stopped.
    9. `.claude/skills/` == `.agents/skills/` (0 diffs), 0 CRLF bytes in all modified/new files, 0 discard arms over `AppError`/`Outcome`.
- **Exact verification command:**
  ```powershell
  $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
  dotnet build PatientBooking.App.slnx -c Release
  dotnet format PatientBooking.App.slnx --verify-no-changes
  dotnet test PatientBooking.App.slnx
  dotnet tool restore
  dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api
  dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive
  docker build -t patientbooking-api:verify .
  ```
