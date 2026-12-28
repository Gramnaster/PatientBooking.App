# Phase 13 Execution Plan: Conformance Suite, ReadyToRun & Load Gate

Companion to [phase-13.md](phase-13.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Where this file and `phase-13.md` disagree, this file wins. Written 2026-12-27 at `b9c693e`. Status: Stage A in progress.

## Starting point (`measured`, 2026-12-27)

| Fact | Value |
|---|---|
| Baseline commit and CI run | `b9c693e`, run `52077627788`, 664 of 664 tests in 14m 01s |
| Baseline image (before ReadyToRun) | `ghcr.io/gramnaster/patientbooking-api@sha256:af8fbd7b2574e5f24fe2cabed0d1ca3d412f5691b6201ea9e3d4b2ae9219928e`, 395.8 MB as Docker reports it on the VPS |
| `docs/openapi/v1.json` SHA-256 | `183c48582b906f8712f30d1e3f3b14787534ceaf01b6c48d8a1f85b32744e19b` |
| Operations | 56 on 44 paths, 42 with Bearer and 14 without |
| Production memory, idle | About 926 MiB for the five containers: Kafka 616, api 174, RabbitMQ 92, PostgreSQL 41, Valkey 4 |
| VPS | 2 vCPU, 7.8 GiB, shared by staging, production and other apps |
| Dev PC | 24 threads. Free RAM was 5.1 GiB. `k6` is not installed. |

## Success criteria

1. Every operation in `docs/openapi/v1.json` is checked against each role over real HTTP. A new operation fails the suite until
   someone classifies it.
2. Each error class returns `application/problem+json` with its documented status, and no body leaks a stack trace or personal data.
3. The 664 existing tests pass, and `v1.json` changes only for `2fa/disable`, `2fa/setup` and `external` (F2, F5, F6, F8).
   Its new SHA-256 is `a645bf581127f822109325d0aa27c1d2e1bf0c55395880dff47a8b9121d74d75`.
4. ReadyToRun ships only with measured numbers for cold start, image size and idle memory, before and after.
5. The load run gives latency, error rate, SQL per request, drain time and memory from a script anyone can repeat, with 0 responses
   of 5xx and at most 2.5 GiB for the five services at steady load.
6. Builds have 0 warnings, the format check exits 0, there are no pending model changes, and every file is LF.

## Corrections to `phase-13.md`

| Spec says | Do this instead |
|---|---|
| `WebApplicationFactory<Program>` or the built API | Start the built API as a separate process on a free port. `TestServer` has no client address, so it cannot prove the `X-Forwarded-For` rules, and the factory needs a code reference to the Api. |
| Exercise 56 endpoints for every role | The limiter allows 100 requests a minute per address, with 10 more queued. The matrix alone exceeds that. Each test client sends its own `X-Forwarded-For` through a trusted loopback proxy setting. The limiter stays as it is. |
| Triggers on `OutboxMessages` hold the async propagation | They hold the HTTP request, because the outbox row is written inside the booking transaction. Use a trigger that waits on an advisory lock to line up racing requests, then release it. Hold propagation by pausing the broker container. |
| `docker build` locally for the before and after numbers | Publish for `linux-x64` on the host, where restore works, then copy the output into the runtime image. The Dockerfile itself is proven in GitHub Actions. |
| `k6` against the Compose stack | A separate `perf/compose.yaml`. `pg_stat_statements` needs a server start option, and the deploy files stay untouched. |
| Passkey sign-in inside the load script | Password sign-in only. `k6` has no authenticator, and `PasskeyEndpointTests` covers the ceremony. |
| Local p95 under 10 ms | Applies to cached clinic reads on the dev PC. It says nothing about the 2 vCPU VPS. |
| ReadyToRun with `runtime-async=on` | Microsoft's .NET 11 notes list ReadyToRun support for runtime async. This solution has not been tried with both, so Task 6 checks it first. |

## Decisions

All pre-production decisions below run autonomously from the repo priority order (**Correctness > Security > Performance > Simplicity**) and are recorded in the execution record or ADR 016. Only production deploys and production migrations pause for JP.

| # | Topic | Resolution | Who |
|---|---|---|---|
| D1 | Where load runs | On the dev PC with GHCR and locally published images. Never on the VPS, because production shares it. Needs about 8 GiB free RAM; if free RAM is below threshold, add a manual non-prod GitHub Actions workflow (`workflow_dispatch`, zero production references) as fallback. | Auto |
| D2 | ReadyToRun in the `Dockerfile` | Ship automatically if Task 6 proves cold start improves and idle memory grows by no more than 10%; otherwise keep off and document in ADR 016. | Auto (after Task 6) |
| D3 | Coverage step in CI | Add a summary with no minimum in the `build:` job of `.github/workflows/ci-cd.yml` (leaving `deploy-production:` untouched) and add `Microsoft.Testing.Extensions.CodeCoverage` (18.12.0 is published). The conformance suite adds nothing to it, since the API runs in another process. | Auto |
| D4 | `InvariantGlobalization` | Try it, and leave it off unless every test passes and the saving is worth having. String normalization may differ without ICU (`inferred`), which could change the lookup hash of a non-ASCII email and lock that user out. Task 7 tests exactly that. | Auto |
| D5 | Compose memory limits | Set conservative limits from the Task 10 load numbers (at least 1.5x observed peak per container, staying within the 2.5 GiB steady-state budget) and verify on staging. Today only Kafka has one. | Auto (after Task 10) |
| D6 | `AGENTS.md` | Updated on 2026-12-28 with 56 routes, Phase 12 done, `PatientBooking.ConformanceTests`, and production-only pause policy. | Done |
| D7 | Load thresholds | Fail on any 5xx, on cached reads with p95 of 10 ms or more, and on more than 2.5 GiB. Record the other latencies in the first run instead of inventing limits. | Auto |

## Tasks

One coder at a time, `Edit`/`Write` only, all files written before the first build. Only one Docker suite runs at once
(`--max-parallel-test-modules 1 --parallel none`). Set `model` and `effort` on every worker.

### Stage A: conformance suite

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 0 | Preflight: `git status`, quotas, Docker, free RAM, health of both environments | Haiku `low` | Values reported |
| 1 | Create `PatientBooking.ConformanceTests` with a host fixture: PostgreSQL, RabbitMQ, Valkey, Kafka and smtp4dev containers, the migration through `--migrate`, then the API process in Production mode with generated keys. Admin comes from `AdminSeed`, an employee and patients from the API, and email confirmation from one SQL update. The breach check must not reach the internet; it fails open when unreachable. | Sonnet `high` | Health is 200, all three roles sign in, the process and containers are gone afterwards, the project references no other project |
| 2 | Authorization matrix, read from `docs/openapi/v1.json`: anonymous, patient, employee in and out of their clinic, and admin | Sonnet `medium` | 56 of 56 classified, a removed classification fails, no 5xx |
| 3 | Error contract (400, 401, 403, 404, 405, 409, 415, 429), then the proxy rules on a second API process that does not trust loopback | Sonnet `medium` | A forged address neither escapes the limiter nor spends another client's window |
| 4 | Same-key storms, overlapping slots, and accept, cancel and complete races, checked in PostgreSQL, Kafka and the hub | Sonnet `high` | 100 repeats pass with no fixed delays. A deliberately broken rule fails each test, then is reverted. |
| 5 | Review: Sonnet `medium`, then Astra `xhigh` and Neon `xhigh` in parallel through `delegate_task`, read-only, with a tree fingerprint before and after. Fix, then one full gate. | Haiku `low` for the gate | Existing 664 pass plus the new tests |

The suite covers what a client sees. Rules that `PatientBooking.Api.Tests` already proves in process get one check over HTTP here,
not a second copy.

### Stage B: container

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 6 | Publish with and without ReadyToRun, and measure both images 10 times each: time to `/health/ready` 200, size and idle memory. Confirm that async methods are precompiled. | Sonnet `medium` | Table with medians and spread. Apply `Dockerfile` change if D2 passes. |
| 7 | `InvariantGlobalization` trial, including a sign-in for a non-ASCII email created with ICU on | Sonnet `medium` | Verdict with evidence |
| 8 | `scripts/CheckDotNetCoverage.cs` and the `build:` coverage step in `.github/workflows/ci-cd.yml` | Sonnet `low` | Runs on real reports and CI diff leaves `deploy-production:` untouched |

### Stage C: load

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 9 | `perf/compose.yaml`, `perf/k6/lib.js`, `clinic-reads.js`, `booking-lifecycle.js`, `signalr-fanout.js`, using the `grafana/k6` image pinned by version. Every virtual user has its own forwarded address. | Sonnet `medium` | A one-minute smoke run has 0 errors and no 429 |
| 10 | Baseline and ReadyToRun runs: idle, steady, burst, drain. Collect `k6` results, `pg_stat_statements` and `docker stats`. | Haiku `low` runs, main judges | Three steady runs, with the spread reported |
| 11 | Apply Compose memory limits from the measured load numbers (D5) | Main | `docker compose config --quiet` passes and limits stay within budget |

`signalr-fanout.js` needs MessagePack framing in plain JavaScript. If that takes more than a small helper, use JSON in `k6` and say so.
`PatientBooking.Benchmarks` already compares the two formats.

### Stage D: close-out

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 12 | ADR 016, `docs/deployment.md`, the `phase-13.md` results, and the handoff scorecard | Sonnet `low` | Links resolve, every number names its command |
| 13 | Closing review by Astra and Neon, full Haiku gate, atomic commit(s) and `git push origin master` (staging deploy), staging check, `spannercg sync`, and 2 to 3 teach-back questions | Main, Haiku `low` | CI is green, staging runs the new image, production awaits JP |

## Risks

- CI already spends 14 minutes on tests. If the conformance suite adds more than 5, propose a split to JP.
- The dev PC may not have the memory for five containers, `k6` and an IDE. A run that swaps is thrown away, not reported.
- Two API processes and five containers must be cleaned up when a test crashes, or later runs fail on leftovers.
- Phase 12 still has the waitlist smoke test on staging open. Task 4 covers the same flow locally but does not replace it.

## Stop and ask JP

Only **production deployment** (GitHub Required Reviewer), **production database migrations**, edits to `deploy-production` in CI, governance/hook files, missing secrets, or destructive actions pause for JP. Everything before production (defects, security fixes, contract updates in `approved-breaking-changes.json`, `Dockerfile`, non-prod `ci-cd.yml` steps, Compose limits, commits, and pushes to `master` deploying staging) runs automatically after checks and required reviews pass.

## Execution record

| Task | State | Evidence |
|---|---|---|
| 0 | Done | 2026-12-27: Docker 29.10.2, both environments ready, all quotas above 89%, 4.6 GiB of RAM free. |
| 1 | Done, uncommitted | `measured`: the API runs as its own Production process against five containers. 7 of 7 tests twice, and 7 of 7 in Release. About 26 s per run. Linux is untested. `ArchitectureTests` 45 of 45. |
| 2 | Done, uncommitted | `measured`: 56 of 56 operations classified (14 public, 12 any signed-in user, 8 patient, 11 admin, 11 clinic staff). 67 of 67 tests twice, 32 to 36 s. A deleted row and a wrong class each failed the right test, then were reverted by hash. No authorization defect found. |
| 3 | Next | Add one case: an employee using their own clinic in the route with another clinic's booking id. |
| 4 to 13 | Not started | |

### Findings

| # | Finding | State |
|---|---|---|
| F1 | **Defect.** When the breached-password service is slow, registration answers 500 instead of failing open. `HaveIBeenPwnedPasswordChecker` catches `HttpRequestException` and `TaskCanceledException`, but the resilience handler throws Polly's `TimeoutRejectedException` (`measured` on register). Reset password and create employee use the same checker, and an open circuit breaker likely does the same (`inferred`). | Fixed, uncommitted. JP approved on 2026-12-28. A response that stalled after its headers also hung, and one 4 s deadline now covers it. |
| F2 | `POST /api/Auth/2fa/disable` needs only an access token, while adding a passkey also asks for the current password. A stolen token can therefore switch off the second factor. It works as documented, and changing it changes the contract. | Fixed, uncommitted. JP approved the contract change on 2026-12-28. The route needs `currentPassword`. |
| F3 | CI runs `dotnet test` on the whole solution, which may now run both container suites at the same time (`inferred`). `--max-parallel-test-modules 1` in the workflow prevents it. | Applied on 2026-12-28 in `.github/workflows/ci-cd.yml` (line 53). Non-production CI edits are now allowed via `Edit`/`Write` while `deploy-production:` stays locked. |
| F4 | The suite needs well over 1 GiB on top of the running apps. Free RAM fell to between 0.9 and 2 GiB during runs. | Run it with other apps closed |
| F5 | `GET /api/Auth/2fa/setup` returns the live authenticator key to any access token, even when 2FA is on (`inferred` from source). | Fixed after dual review. Answers 409 `auth.two-factor-already-enabled` while 2FA is on. |
| F6 | Google sign-in issues a full session without the second factor, even when the account has 2FA on (`inferred` from source). | Fixed after dual review. Google sign-in returns the same pending-token challenge as a password login, and saves no Google link until 2FA is off. Lockout still does not apply to Google, since it guards against password guessing and would let anyone lock the owner out. |
| F8 | Google sign-in linked to an existing account by email even if that email was never confirmed, and kept its password. Whoever registered the address first could later sign in with it (`inferred` from source). | Fixed with F5 and F6. Linking an unconfirmed account confirms the email, takes Google's names and removes the password, also for accounts linked earlier. An existing account links only for a Gmail or Workspace address (403 `auth.external-link-not-allowed`), because Google vouches for current ownership of those alone. |
| F7 | A refresh rotation that commits during `RevokeAllActiveAsync` can leave its new token alive (`inferred`). It affects password reset, account deletion and turning 2FA on or off. | Prove it in Task 4 before a fix |
