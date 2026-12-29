# Phase 13 - Black-Box Conformance Suite, Release Container Hardening (`PublishReadyToRun`), `k6` Full-Stack Load Gate & `IndustrialHinterlands.App` Transfer Playbook

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.
The execution plan is [phase-13-tasks.md](phase-13-tasks.md). Where the two disagree, that file wins.

## 1. Context & Settled Decisions
- **Why a dedicated Phase 13 finale (instead of overloading Phase 12):**
  1. Keeps Phase 12 purely focused on Kafka `4.4.0` KRaft, analytics projections, and offset-0 replay within a clean session window.
  2. Verifies the *entire* 56-endpoint, 5-service system (`postgres:18.7-alpine` + `valkey:9.2.2-alpine` + `rabbitmq:4.3.4` + `apache/kafka:4.4.0` + `api`) end-to-end as a black box.
  3. Produces hard, reproducible local numbers (`req/s`, `p50`/`p95`/`p99`, CPU/req, `pg_stat_statements` SQL/req, cold start, idle/load/peak `docker stats` RAM) right before transferring the verified stack into `IndustrialHinterlands.App`.
- **Zero production API regressions:** Phase 13 adds zero new business routes (56 routes stay byte-identical, OpenAPI `3.2.0` unchanged). Every edit hardens verification, container startup/runtime efficiency, CI tooling, or documented operational limits.
- **Keep Tiered JIT + Dynamic PGO (`PublishReadyToRun=true`, NOT Native AOT):** `PublishReadyToRun=true` compiles assemblies ahead of time for fast cold starts while allowing .NET 11's Tiered JIT and Dynamic PGO to recompile hot methods with live profile data under steady load.

## 2. Target Metrics
- **New Test Project:** `PatientBooking.ConformanceTests` (xUnit v3 on Microsoft.Testing.Platform, zero `<ProjectReference>` to `Domain`, `Application`, or `Infrastructure` internals, hitting the compiled API purely over HTTP, SignalR, and PostgreSQL).
- **CI Tooling:** Single-file `.NET 11` script `scripts/CheckDotNetCoverage.cs` (`#:property PublishAot=false`) run via `dotnet run scripts/CheckDotNetCoverage.cs` to merge Cobertura coverage reports across test projects in GitHub Actions without brittle shell XML parsing.
- **Load & Latency Suite:** `perf/k6/` (`clinic-reads.js`, `booking-lifecycle.js`, `signalr-fanout.js`, `lib.js`) using free open-source `k6`.
- **Full 5-Service Production RAM Budget (`docker stats` under `k6` load):** Combined steady-state footprint **<= 2.5 GiB** on JP's `7.75 GiB` Dokploy VPS (leaving > 4 GiB headroom).
- **OpenAPI `3.2.0`:** Byte-identical SHA-256 to Phase 12 baseline (56 operations, 0 unmarked).

## 3. Planned Changes

1. **Black-Box HTTP Conformance Suite (`PatientBooking.ConformanceTests`):**
   - Add `PatientBooking.ConformanceTests` to `PatientBooking.App.slnx` (referencing only `xunit.v3`, `Npgsql`, `Microsoft.AspNetCore.SignalR.Client`, `Testcontainers.*`, and running against the built API / `WebApplicationFactory<Program>` without touching internal handlers or entities).
   - **`AuthorizationMatrixConformance`:** Exhaustively exercises every one of the 56 endpoints across Anonymous (`401`), Patient, Employee (own clinic vs another clinic `403`), and Admin, asserting zero route leaks and zero unexpected `500` responses.
   - **`ErrorContractConformance`:** Proves every error class (`400` validation with `extensions.code = validation-failed`, `400` malformed JSON, `401`, `403`, `404` unmatched route, `405` method not allowed with `Allow` header, `409` concurrency/slot overlap, `429` rate limit with `Retry-After`) conforms strictly to RFC 9457 `ProblemDetails` with zero stack-trace or PII leaks.
   - **`IdempotencyAndConcurrencyConformance`:** Fires N parallel `POST` booking requests with the same `Idempotency-Key` (proving exactly 1 created booking and identical returned IDs) and parallel overlapping slot requests (proving `23P01` yields exactly 1 success and N-1 `409` conflicts).
   - **`ProxyAndRateLimitConformance`:** Sends spoofed `X-Forwarded-For` headers from an untrusted client IP and proves `TrustedProxies` ignores the forged header so the IP rate limiter triggers `429` reliably.
   - **`OutboxRaceConformance`:** Uses temporary PostgreSQL `BEFORE INSERT` triggers on `OutboxMessages` to deterministically hold async workflow/event propagation during racing HTTP cancel/accept/complete requests, then releases rows and verifies end-to-end invariants across PostgreSQL, RabbitMQ, Kafka, and SignalR with zero `Task.Delay` flakiness.

2. **Release Container Hardening & Runtime Benchmark (`Dockerfile`, CI, `AGENTS.md`):**
   - Update `Dockerfile` to restore and publish with `--use-current-runtime -p:PublishReadyToRun=true` (keeping `TreatWarningsAsErrors` and full analyzer build clean, non-root runtime user, and `api-keys` mode 700 intact).
   - Evaluate `InvariantGlobalization=true` empirically against all 56 endpoints, `Npgsql`, `PersonalDataProtector`, and tests (remembering clinic ICU collation runs inside PostgreSQL 18, not .NET). Enable only if 100% of unit, integration, and conformance tests pass with zero formatting/culture regressions; otherwise record the exact blocking dependency in ADR `016`.
   - Measure and record Release container deltas: image size (MiB), container cold start to `/health/ready` `200` (ms), and idle RSS (MiB) before vs after `PublishReadyToRun=true`.
   - Add `scripts/CheckDotNetCoverage.cs` (`#:property PublishAot=false`, `#:property ImplicitUsings=enable`, `#:property Nullable=enable`) and wire a non-flaky line-coverage summary step into `.github/workflows/ci-cd.yml` (excluding `Migrations/` and `obj/`).
   - Audit whether nested `AGENTS.md` files (e.g. `PatientBooking.Api.Tests/AGENTS.md`) reduce root `AGENTS.md` size while keeping every invariant discoverable.

3. **Full-Stack `k6` Load, Latency, Catch-Up & Memory Gate (`perf/k6/`):**
   - Add repeatable `k6` harness under `perf/k6/`:
     - `clinic-reads.js`: fixed-rate read workload exercising `HybridCache` L1/L2 cached clinic catalog, schedules, and raw `Npgsql` clinic boards (`p95 < 10 ms` locally, `0%` errors).
     - `booking-lifecycle.js`: steady-state mixed workload (reads, Passkey/password auth, `Idempotency-Key` booking creation, check-in, completion, cancellation -> RabbitMQ waitlist -> Kafka analytics) followed by a high-VU peak burst (`0%` 5xx, bounded p95/p99), plus post-burst measurement of outbox/saga catch-up seconds until all `OutboxMessages` drain.
     - `signalr-fanout.js`: concurrent SignalR MessagePack clients verifying live push latency does not degrade HTTP write ack times.
   - Run `k6` against the complete 5-service Release Compose stack (`postgres:18.7-alpine` + `valkey:9.2.2-alpine` + `rabbitmq:4.3.4` + `apache/kafka:4.4.0` + `api`) and collect:
     - `req/s`, `p50`/`p95`/`p99` per endpoint class, error rate (`0%` 5xx).
     - `pg_stat_statements` SQL statements per HTTP request and DB time per request.
     - `docker stats` idle, steady-load, and peak-load memory across all 5 containers (asserting **<= 2.5 GiB** combined steady-state RAM for JP's `7.75 GiB` Dokploy VPS).
   - **Production-Only Gate:** Apply measured `Dockerfile` and Compose resource-limit tuning automatically, push to `master` (CI + staging deploy), and verify staging; only **production deployment** waits for JP's approval.

4. **ADR `016` & Final Close-Out Docs:**
   - Write `docs/decisions/016-conformance-r2r-and-k6-performance-baseline.md` recording the full empirical scorecard and the `InvariantGlobalization` verdict.
   - Update `AGENTS.md`, `docs/deployment.md`, `docs/net11-modernization-handoff.md` (Phase 13 DONE, final test floor, full scorecard), and sync `.claude/skills/` == `.agents/skills/`.

## 4. `IndustrialHinterlands.App` Transfer Matrix (Close-Out Reference)

| Pattern Proved in `PatientBooking.App` (Phases 1 to 13) | Port to `IndustrialHinterlands.App`? | Exact Target Milestone & Notes |
|:--|:--|:--|
| `.NET 11` `runtime-async=on` + `CentralPackageTransitivePinningEnabled=true` + `.ShortCircuit()` probes + `AddNpgsqlInstrumentation()` + `PublishReadyToRun=true` | **Yes (Immediate)** | Add to `api/Directory.Build.props`, `api/Directory.Packages.props`, `Dockerfile`, `HealthEndpoints.cs`, `ApiModule.cs`. |
| C# 15 `union` + `closed` errors + PG `40001`/`40P01` -> `409` + routing 404/405 `ProblemDetails` | **Yes (Immediate)** | Keep frozen 28-code wire contract identical; switch internal `Result`/`Error` and centralize PG conflict handling. |
| `TngTech.ArchUnitNET` (core) + static SQL boundary scanner + DFS `.csproj` check + `CsCheck` + plain xUnit `GoldenFile.cs` + `BenchmarkDotNet` | **Yes (Immediate)** | Fuzz the hand-written JSON Patch applier, prototype guards, and cursor codec; enforce layer and SQL boundaries mechanically. |
| `Aspire 17` + `Aspire.Hosting.JavaScript` `17.0.2` (`AddViteApp().WithPnpm()`) | **Yes (Local Dev Only)** | One-command Postgres + API + React/Vite/pnpm + OTel Dashboard locally; keep `compose.yaml` + `cloudflared` untouched for VPS prod. |
| `postgres:18.7-alpine` + `NoResetOnClose = true` (after session-state audit) + tuned `MaxAutoPrepare` + `SqlFilters.Where(...)` + `Guid.CreateVersion7()` + `NpgsqlBatch` + `unnest(...)` batch SQL + raw `Npgsql` reads + `RecyclableMemoryStream` + HTTP `JsonSerializerContext` | **Yes (P2 / G4 Protected Saves)** | Collapses `NodeSaveStore`'s 7 SQL round trips to 2 (targeting `< 10 ms` PATCH), removes ~1.5 `DISCARD ALL` calls/req, and eliminates the 9.5 MB LOH spike on 512 KiB JSONB patches. |
| Release pooled DB connection before CPU/HTTP work + `AfterCommit` outbox pulse on `email_jobs` | **Yes (P2 / G2)** | Prevents pool starvation during OAuth/Turnstile/hashing calls and eliminates 2-second wake misses on `email_jobs`. |
| `TrustedProxies` CIDR allowlist + `Microsoft.Extensions.Http.Resilience` `11.1.0` + `AllowsCachingPolicies => true` invariant | **Yes (G2 External Logins)** | Hardens IP rate limiting behind `cloudflared`, protects Google/Facebook/X/Yahoo OAuth callbacks and Turnstile, and prevents per-request auth-policy rebuilds. |
| `.NET 11` Passkeys (`IdentitySchemaVersions.Version3`) + optional TOTP 2FA + NIST SP 800-63-4 passwords | **Yes (G2 / Auth Upgrade)** | Keep same-origin `HttpOnly` cookie + PostgreSQL `ITicketStore` + backend OAuth 2.1/OIDC PKCE social login (skip self-hosted OAuth server). Add `.NET 11` Passkeys via cookie-native `SignInManager`, optional TOTP authenticator 2FA (for password accounts / GMs), and 15+ char passphrase policy with static breached-password denylist (zero composition rules). |
| SignalR 11 + MessagePack + `AllowStatefulReconnects` + `CloseOnAuthenticationExpiration` + bounded `Channel<T>` fan-out + `UserConnectionRegistry` | **Yes (P3 / G5 Collaboration)** | Powers `CampaignHub` presence + operation broadcasts without stalling HTTP PATCH acks. |
| `HybridCache 11.1.0` (colocated keys/invalidation; L1 first, `valkey/valkey:9.2.2-alpine` L2 + SignalR backplane later) + raise `compose.yaml` `api` RAM cap | **Yes (L1 Now; Valkey L2 When Ready)** | Raise `api` Compose `memory` limit from `512M` to `1G` to `1.5G` (VPS has `7.75 GiB`) for L1 `HybridCache`, SignalR, 512 KiB patches, and exports. Start L1-only, then slip in Valkey `9.2.2-alpine` L2 with a 2-line DI + Compose change and zero feature-handler edits. |
| Black-box HTTP Conformance Suite + `k6` load & latency gates + `scripts/CheckDotNetCoverage.cs` | **Yes (P2 / P3 Quality Gates)** | Verifies `< 10 ms` PATCH, `150 ms` PH RTT, `250 ms` peer-paint budgets, and full auth/error contract stability. |
| Portrait image sanitization (not needed in `PatientBooking.App`) | **Add Directly in `IndustrialHinterlands.App`** | Use `SkiaSharp 4.159.0` (MIT) or `NetVips 3.2.0` (MIT) tested inside `aspnet:11.0-resolute-chiseled` (avoid `SixLabors.ImageSharp` split license). |
| Global HTTPS Zstd compression | **Do NOT Copy Blindly** | `IndustrialHinterlands.App` uses cookie auth + user-authored JSON (BREACH risk); keep dynamic cookie responses uncompressed and let Cloudflare compress static Worker assets. |
| RabbitMQ (`waitlist`) & Apache Kafka (`analytics`) | **Do NOT Port** | `IndustrialHinterlands.App` runs a single API container on an `internal: true` network with a PostgreSQL `email_jobs` outbox and zero multi-consumer analytics need. |

## 5. Verification Gate (Phase 13 - Grand Finale Gate)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
4. `dotnet test PatientBooking.App.slnx` -> all unit, integration, `ArchUnitNET`, static SQL/DFS, `CsCheck`, `GoldenFile.cs` snapshots, JSON Schema/zero-PII, and `PatientBooking.ConformanceTests` green (report MTP counts).
5. `dotnet run scripts/CheckDotNetCoverage.cs -- <resultsDir>` -> clean merged Cobertura summary matching CI gate.
6. Navigator: `get_endpoint_map` -> **56** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
7. `/openapi/v1.json` -> SHA-256 identical to Phase 12 baseline (`3.2.0`, 56 operations); stop `PatientBooking.Api.exe`.
8. The Release image builds with `PublishReadyToRun=true` in GitHub Actions and runs on staging. A local `docker build` cannot restore packages behind this PC's TLS proxy (`NU1301`), so report it as blocked. Cold-start ms, image size MiB, and idle RSS recorded vs pre-R2R baseline.
9. `k6` full-stack load run + `pg_stat_statements` + `docker stats` against the 5-service Release Compose stack pass latency/error thresholds and stay **<= 2.5 GiB** combined steady-state RAM; push to `master` to verify on staging, leaving production deployment gated on JP's approval.
10. Clean Linux restore/format/Release build passes 0/0 in GitHub Actions (blocked locally, as in item 8); pure LF everywhere; `.claude/skills/` == `.agents/skills/`; 0 discard arms; 0 vulnerable packages.

---

## Completed Implementation & Empirical Results (filled at Phase 13 close-out)
Written 2026-12-29. Decisions and full figures are in
[ADR 016](../decisions/016-conformance-r2r-and-k6-performance-baseline.md). Production approval is
still open.

### Results (`measured`)

- **Conformance:** `PatientBooking.ConformanceTests` has 100 tests. A local full suite run passed 804/804 in 28m 15s with
  `CONFORMANCE_RACE_REPEATS=100`. CI run `52467059437` (commit `e417341`) passed 806: 706 Api tests in 16m 12s and 100
  conformance tests in 3m 49s. Staging deployed. The first Linux run of the suite was CI run `52461357170` (`6ae8459`).
  After the closing review fixes the local suite passed 808/808.
- **Coverage:** 93.8% lines (7036/7498) and 82.4% branches (1854/2250) from Api.Tests in the same CI run.
- **ReadyToRun:** start to ready went from 4220 ms to 2939 ms (medians of 10 alternating runs, dev PC). Idle RSS rose 4%.
- **`InvariantGlobalization`:** stays off, because it breaks sign-in for a decomposed accented character.
- **Load:** three runs of `python perf/run.py` had 0 5xx and 0 429, cached clinic read p95 of 0.61 to 0.72 ms, and at
  most 1225 MiB across the five services.
- **Contract:** 56 operations. `docs/openapi/v1.json` SHA-256 is
  `4b0ada2cb6319de9f20a1eab6be06bceb391ca1279348183e25fb652c919677c`.
- **Defects:** the findings table in [phase-13-tasks.md](phase-13-tasks.md#findings) lists F1 to F17.

### Where the result differs from the plan above

- The conformance suite starts the built API as a separate process. It does not use `WebApplicationFactory`.
- The OpenAPI document is not byte-identical to Phase 12. The fixes for F2, F5, F6, F8 and F9 changed `2fa/disable`,
  `2fa/setup`, `external` and `2fa/login`. No route was added.
- The coverage script reads one Cobertura report and merges nothing, because only Api.Tests collects coverage. It enforces
  no threshold.
- The `Dockerfile` publishes with `-r linux-x64`, not `--use-current-runtime`.
- Compose limits are api 768m, postgres 768m, valkey 256m, kafka 1g (unchanged) and none for rabbitmq. They held in a
  load run with the API on 2 CPUs. That run missed the 10 ms cached-read limit in one script (p95 303 ms) while 40 users
  signed in at once, see F15. `docker-compose.staging.yml` has the same limits.
- A local `docker build` cannot restore packages on the dev PC (`NU1301`). The image was proven in CI and on staging.
- `signalr-fanout.js` uses the JSON hub protocol, because a MessagePack decoder in plain JavaScript was too large for the
  script.
- Load ran with shortened phases (10 s idle, 45 s steady, 20 s burst, 15 s drain) on the dev PC, never on the VPS.
