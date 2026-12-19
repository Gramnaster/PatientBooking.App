# Phase 7 - Aspire 17 Orchestration, ServiceDefaults & Docker Compose Publishing (Dokploy Cutover)

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- **Single-command local dev (`PatientBooking.AppHost`):** `aspire run` boots SQL Server 2022, RabbitMQ (`4.3.4-management-alpine`), `smtp4dev` (local run mode only), and `PatientBooking.Api` on the host with wired connection strings, health-gated SQL startup, non-blocking RabbitMQ startup, and the live Aspire OpenTelemetry Dashboard. **Revised at Gate 2:** a booking or registration produces two traces, not one. Trace 1 covers HTTP -> SQL (including the `EmailOutboxMessages` insert). Trace 2 covers `EmailOutboxDispatcher` -> RabbitMQ publish -> `EmailDeliveryConsumer` -> SQL dedup (`SentEmailNotifications`), with the consumer span parented to the publish span. Joining the two needs the outbox row to carry a `traceparent`, which is deferred to the PostgreSQL/Workflow outbox phases (an EF migration on `EmailOutboxMessage`). OpenTelemetry exports traces and metrics; Serilog still handles structured logging.
- **Shared telemetry & defaults (`PatientBooking.ServiceDefaults`):** Consolidates OpenTelemetry (OTLP traces and metrics, plus the RabbitMQ.Client publish/consume sources), service discovery, and `[ShortCircuit]` health probes (`/health/live`, `/health/ready`) without duplicating Phase 6's registrations or breaking Serilog.
- **Dokploy Compose stays hand-written (revised at Gate 2, option C):** `Aspire.Hosting.Docker` was probed and not adopted (ADR 008 section 7). The root `docker-compose.yml` is untouched and remains the single deploy source, and its Dokploy and operational invariants hold (external `dokploy-network`, named `api-keys` Data Protection volume, `sqlserver-data` and `rabbitmq-data` volumes, `./Logs:/app/Logs`, loopback-only `127.0.0.1:15672:15672`, no public `1433`/`5672`, manual `migrator` under `profiles: ["tools"]`, non-blocking RabbitMQ startup, and zero committed secrets).
- **AI agent integration:** `aspire@aspire-skills` is already installed globally (Claude Code plugin + user `.agents/skills/`), so Phase 7 only verifies `aspire doctor` and optional `--mcp` live-runtime wiring without dropping skill files into repo `.claude/skills/` or breaking `.claude/skills/` <-> `.agents/skills/` parity.
- **Solution & test health:** 0 warnings / 0 errors under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, `<Features>runtime-async=on</Features>`; `dotnet format --verify-no-changes` clean; full Testcontainers integration suite remains green (all Phase 6 tests preserved).

## Root Causes Observed
1. **Disconnected local dev, production deploy, and observability surfaces:**
   - Local infrastructure lives in `docker/dev.compose.yaml` + `.env.dev` + manual `user-secrets`, production deployment lives in a separate hand-maintained `docker-compose.yml`, and OpenTelemetry/health wiring lives inline in `PatientBooking.Api/Program.cs`.
2. **No unified local distributed trace viewer:**
   - Correlating an HTTP booking request through EF Core SQL queries, the outbox table, RabbitMQ publish/consume, and SMTP delivery requires juggling Seq logs and separate broker/SMTP UIs.
3. **No live-runtime agent tooling:**
   - Coding agents cannot query live running resources, console logs, or OpenTelemetry traces until the Aspire 17 CLI (`aspire doctor`) and optional `--mcp` wiring are configured.

## Planned Changes
1. **Aspire 17 Toolchain & Compatibility Probe (before modifying production files):**
   - Check/install the Aspire 17 CLI (`aspire --version`, `aspire doctor`) and verify container runtime detection (Docker Desktop).
   - Verify Aspire 17 NuGet package versions on NuGet before pinning centrally in `Directory.Packages.props`.
   - Probe compatibility with SDK `11.0.101`, `net11.0`, `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, `<Features>runtime-async=on</Features>`, and `cwm-roslyn-navigator` (`get_project_graph`, `get_diagnostics`).
   - Confirm whether Aspire 17's `AddDotnetProject` works cleanly with `Aspire.Hosting.Docker` `aspire publish` (or if `AddProject<Projects.PatientBooking_Api>` is required for Compose image/build publishing); record the measured result.

2. **Add `PatientBooking.ServiceDefaults`:**
   - Add `PatientBooking.ServiceDefaults` to `PatientBooking.App.slnx` (inheriting `Directory.Build.props`, zero duplicated project properties, central package versions in `Directory.Packages.props`).
   - Move/consolidate Phase 6's OpenTelemetry tracing/metrics/logging (keeping ASP.NET Core 11's native `Microsoft.AspNetCore` activity source, EF Core/HTTP/RabbitMQ instrumentation, and OTLP exporter), `AddServiceDiscovery()`, `ConfigureHttpClientDefaults` standard resilience, and `[ShortCircuit]` `/health/live` + `/health/ready` endpoint mapping into `AddServiceDefaults()` / `MapDefaultEndpoints()`.
   - Verify `PatientBooking.Api` calls `builder.AddServiceDefaults()` and `app.MapDefaultEndpoints()` cleanly without double-registering health checks, OTel providers, or interfering with Serilog or the `--migrate` short-circuit exit path.

3. **Add `PatientBooking.AppHost` (Code-First Local Orchestration):**
   - Add `PatientBooking.AppHost` to `PatientBooking.App.slnx` referencing `PatientBooking.Api` (or targeting its `.csproj` via `AddDotnetProject`). Keep the inward 5-layer core untouched (`Common <- Domain <- Application <- Infrastructure <- Api`; `Api -> ServiceDefaults`; `AppHost -> Api`).
   - Model resources in `AppHost`:
     - **SQL Server:** `mcr.microsoft.com/mssql/server:2022-latest` with persistent volume (`sqlserver-data`), parameterized SA password (`AddParameter("mssql-sa-password", secret: true)`), and readiness check.
     - **RabbitMQ:** Pinned to `rabbitmq:4.3.4-management-alpine` (matching `MessagingTestFixture.cs`), persistent volume (`rabbitmq-data`), parameterized user/password, management plugin enabled.
     - **smtp4dev (local run mode only):** Guarded by `builder.ExecutionContext.IsRunMode` (`rnwood/smtp4dev`), wired into `EmailSettings__SmtpHost` / `EmailSettings__SmtpPort` locally while production uses parameterized SMTP credentials.
     - **PatientBooking.Api:** Waits for SQL Server (`WaitFor(sqlServer)`), does **not** wait for RabbitMQ to be healthy (preserving the outbox invariant that bookings save even while the broker is down), receives all config/secret parameters through environment mappings matching `Program.cs` options validation.
     - **Manual `migrator` resource:** Configured with explicit start locally (never auto-run on `aspire run`) and emitted under `profiles: ["tools"]` in Compose, executing `dotnet PatientBooking.Api.dll --migrate`.
   - Smoke-test `aspire run`: confirm the Aspire Dashboard loads, `/health/live` and `/health/ready` return `200`, and a real booking request produces an end-to-end correlated trace from HTTP through SQL Server, `EmailOutboxDispatcher`, RabbitMQ, `EmailDeliveryConsumer`, and `smtp4dev`. Stop all Aspire processes afterward.

4. **Aspire Docker Compose Publishing & Dokploy Cutover (`Aspire.Hosting.Docker`):**
   - Add `Aspire.Hosting.Docker` (`builder.AddDockerComposeEnvironment("compose")`) and configure `ConfigureComposeFile` + `PublishAsDockerComposeService` so `aspire publish` emits a Dokploy-compatible `docker-compose.yml` preserving every hard operational invariant:
     - **External Traefik network:** `networks.dokploy-network.external = true`, attached to `api` alongside the stack's default internal network.
     - **PII key preservation:** Named volume `api-keys` mounted at `/app/keys` (critical: never rename or orphan the VPS volume holding existing Data Protection keys), plus `sqlserver-data`, `rabbitmq-data`, and `./Logs:/app/Logs`.
     - **Network exposure:** No host ports published for SQL Server (`1433`) or AMQP (`5672`); RabbitMQ management UI bound loopback-only (`127.0.0.1:15672:15672`).
     - **Startup dependency semantics:** `api` depends on `sqlserver` (`condition: service_healthy`) and `rabbitmq` (`condition: service_started`, not `service_healthy`).
     - **Manual migrations:** `migrator` service under `profiles: ["tools"]` running `dotnet PatientBooking.Api.dll --migrate` (never auto-migrating at startup).
     - **Secrets hygiene:** Every credential and key emitted as `${ENV_VAR}` interpolation matching Dokploy's Environment tab (`MSSQL_SA_PASSWORD`, `JWT_SETTINGS_KEY`, `LOOKUP_PROTECTION_KEY`, `EMAIL_SETTINGS_*`, `GOOGLE_CLIENT_ID`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `ADMIN_SEED_*`), with zero literal secrets in generated YAML or committed `.env`.
     - **Image build vs registry strategy for Dokploy:** Verify how `aspire publish` emits `api` (`build: context: . / dockerfile: Dockerfile` vs container `image:`). Decide explicitly between keeping Dokploy's build-from-repo-Dockerfile flow or switching to CI-built GHCR images, and verify Dokploy's automatic Traefik label injection works with the generated compose file structure.
   - **Approval gate before cutover:** Run `aspire publish`, validate the generated file with `docker compose -f <generated> config`, and present the exact diff against the existing root `docker-compose.yml` (plus any Dokploy Environment/Domain setting changes and rollback steps) to JP for approval before replacing root `docker-compose.yml` or retiring `docker/dev.compose.yaml`.

5. **AI Agent Integration, CI & Documentation:**
   - Global `aspire@aspire-skills` (Claude Code) and user `.agents/skills/aspire*` (Antigravity/Codex) are already installed; run `aspire doctor` and optional `aspire agent init --mcp` (or inspect `aspire agent init` output immediately) only for live-runtime MCP wiring, ensuring no duplicate skill files are added to repo `.claude/skills/` or `.agents/skills/`.
   - Update `.github/workflows/ci-cd.yml` to verify `aspire publish` output stays in sync (or builds cleanly in CI) alongside `dotnet format`, `dotnet build`, and `dotnet test`.
   - Update `AGENTS.md`, `.claude/rules/architecture.md`, `.claude/knowledge/aspnet-dokploy-deployment.md`, and `docs/deployment.md` with the new 7-project layout (`AppHost` + `ServiceDefaults`), `aspire run` local workflow, `aspire publish` workflow, and Dokploy cutover/rollback steps.

## Verification Gate (Phase 7 - Final Initiative Gate)
- **Build:** `dotnet build PatientBooking.App.slnx -c Release` passes with **0 warnings / 0 errors** under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`, and `<Features>runtime-async=on</Features>`.
- **Format:** `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- **Tests (Docker Desktop running):** Full `dotnet test PatientBooking.App.slnx` passes (all baseline + Phase 3 + Phase 6 tests green; verify MTP `Test run summary`).
- **Roslyn MCP:** `get_project_graph` (clean inward 5-layer core + `Api -> ServiceDefaults` + `AppHost -> Api`), `get_endpoint_map` (**0 unmarked auth routes**, **0 MVC controllers**), `get_diagnostics` (**0**), `detect_antipatterns` (**0 high-confidence**, **0 `AP009`**), `get_nuget_packages` (**0 unused packages**).
- **Aspire local smoke:** `aspire run` succeeds; Aspire Dashboard shows `sqlserver`, `rabbitmq`, `smtp4dev`, and `api` healthy; `/health/live` and `/health/ready` return `200`; booking confirmation trace spans HTTP -> SQL -> RabbitMQ -> Consumer -> SMTP; all local Aspire processes stopped cleanly afterward.
- **Docker Compose publish & build:** `aspire publish` succeeds; generated `docker-compose.yml` passes `docker compose config`; all Dokploy invariants verified (`dokploy-network` external, `api-keys` volume intact, `127.0.0.1:15672`, no public 1433/5672, manual `migrator` under `tools` profile, no secrets); `docker build -t patientbooking-api:verify .` (or published image build) succeeds and `--migrate` entrypoint still works.
- **Vulnerabilities & skills parity:** `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` reports none; `diff -r .claude/skills .agents/skills` reports 0 diffs.
- **Close-out:** Update `docs/net11-modernization-handoff.md` marking all 7 phases `DONE` with cumulative before/after metrics vs Pre-Phase-1 (`8815d6c`).

---

## Completed Implementation & Empirical Results (2026-12-19, committed on `master`, `d225e37`..`ccc25c9`)

**Plan deviations (JP's Gate 2 decisions):** the Compose cutover became option C. `Aspire.Hosting.Docker` was probed and removed, `aspire publish` is not part of the workflow, the root `docker-compose.yml` is untouched, and CI has no publish step (ADR 008 section 7). `docker/dev.compose.yaml` stays as the `dotnet watch` + Seq fallback. The ServiceDefaults project has no default resilience handler, because the HIBP client keeps its own (1 s attempt, 3 s total). The Dockerfile gained one `COPY` line for the ServiceDefaults `.csproj`.

**What shipped**
- `PatientBooking.ServiceDefaults`: `AddServiceDefaults()` (OpenTelemetry traces + metrics over OTLP, service discovery, health-check collection) and `MapDefaultEndpoints()` (`/health/live`, `/health/ready`, both `.ShortCircuit()` and anonymous). The Api's inline OTel block, five package references, and `HealthEndpoints.cs` moved here. Sources now include `RabbitMQ.Client.Publisher` and `RabbitMQ.Client.Subscriber`.
- `PatientBooking.AppHost`: SQL Server 2022 (`sqlserver-data`), RabbitMQ `4.3.4-management-alpine` (`rabbitmq-data`), smtp4dev, `api`, and an explicit-start `migrator` (`--migrate`), all on Aspire 17.0.2 with `AddDotnetProject`. `api` does not wait for RabbitMQ.
- ADR 008 (Accepted), and updated `AGENTS.md`, `architecture.md`, `docs/deployment.md`, and `aspnet-dokploy-deployment.md`.

**Measured on the final tree**
| Check | Result |
|:--|:--|
| Release build, `runtime-async=on` | 0 warnings / 0 errors |
| `dotnet format --verify-no-changes` | exit 0 |
| `dotnet test` (MTP) | 144 total / 0 failed / 144 succeeded (4m 09s). The first full run failed 9 tests, all in `MessagingTestFixture.InitializeAsync` with a Docker named-pipe `TimeoutException`; none reached an assertion, and the re-run passed. |
| `has-pending-model-changes` | none |
| `dotnet list package --vulnerable --include-transitive` | none in any project |
| `docker compose config --quiet` (dummy env), `git diff` on root compose | exit 0, unchanged |
| `docker build -t patientbooking-api:verify .` | exit 0 |
| Production `--migrate`, no `App:PublicBaseUrl`, unreachable SQL | reaches "Applying database migrations..." and fails on the SQL connection, with no options-validation error |
| Live `/health/live`, `/health/ready` (via `aspire start`) | 200 `{"status":"Healthy"}`, 200 with `database: Healthy` |
| OpenAPI | 39 operations, no `/health` path; identical to the Task 1 snapshot except the `servers[0].url` port (`50569` under Aspire vs `5199`) |
| Navigator | 8 projects; 39 `minimal-api` routes, 0 unmarked; 0 high / 11 medium (all AP005) antipatterns; no `AppHost -> Api` edge (the reference has `ReferenceOutputAssembly="false"`) |
| `aspire doctor` | 7 passed, 2 warnings (duplicate HTTPS dev certs, static Aspire skills in `~/.agents/skills`), 0 failed |
| Skills parity | 15 files in each directory, 0 differences; no Aspire skill copied into the repo |
| Line endings | 0 CR bytes in the 18 modified or new files checked; `Dockerfile` and the `.slnx` working copies were normalized to LF |
| Discard arms | none in `Common/Results` or `Api/Errors` |
| CI (`.github/workflows/ci-cd.yml`) | No edit needed: it restores, format-checks, builds, and tests `PatientBooking.App.slnx`, which lists both new projects, and builds the Dockerfile. `restore`, `format --verify-no-changes --no-restore`, and `build -c Release --no-restore` passed 0/0 in a clean Linux `dotnet/sdk:11.0` container with no Aspire CLI; the test step was run locally (144/144) because it needs the runner's Docker. |
| `.gitignore` | Added `.env.*` with `!.env*.example`, so `.env.prod` and `docker/.env.prod` are ignored while `.env.example` and `docker/.env.dev.example` stay tracked; `git ls-files -ci --exclude-standard` lists only the pre-existing `.claude/settings.local.json`. `aspire-output/` is not ignored because nothing generates it. |

**Trace result (RabbitMQ spans added, `measured` with `aspire otel spans`):**
- Trace 1: `POST /api/Auth/register` server span, the Identity and Patient inserts, the HIBP GET, and `INSERT [EmailOutboxMessages]`.
- Trace 2: `publish email-delivery` (producer) and `deliver email-delivery` (consumer, parented to the producer with a link), with `SELECT` and `INSERT [SentEmailNotifications]` as children of `deliver`.
- The dispatcher's SQL polling spans are separate single-span traces, and the HTTP trace ID differs from the publish trace ID because the outbox row carries no trace context. Linking them is deferred to the PostgreSQL/Workflow outbox phases.
- The `email-delivery` queue depth was not read through the management API because the generated password is masked in `aspire describe`; delivery is shown by the message arriving in smtp4dev and the dedup insert.

**Not verified:** Dokploy's Traefik labels and the real `dokploy-network` (offline), the RabbitMQ node-name risk on the VPS, and whether `aspire start` changed the local dev-certificate trust state (no `aspire certs` command was run; `aspire doctor` still reports the duplicate-certificate warning that existed before).
