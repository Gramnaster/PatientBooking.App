# Phase 13 Execution Plan: Conformance Suite, ReadyToRun & Load Gate

Companion to [phase-13.md](phase-13.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Where this file and `phase-13.md` disagree, this file wins. Written 2026-12-27 at `b9c693e`. Status: waiting for JP's review.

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
3. The 664 existing tests pass unmodified, and `v1.json` keeps the SHA-256 above.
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

| # | Topic | Resolution | Who |
|---|---|---|---|
| D1 | Where load runs | On the dev PC with GHCR and locally published images. Never on the VPS, because production shares it. Needs about 8 GiB free RAM. The alternative is a manual GitHub Actions workflow, which is a CI change. | **JP** |
| D2 | ReadyToRun in the `Dockerfile` | Show the diff with the Task 6 numbers. Recommended if cold start improves and idle memory does not grow by more than 10%. Pushing it deploys staging automatically. | **JP**, after Task 6 |
| D3 | Coverage step in CI | Add a summary with no minimum. It changes `.github/workflows/ci-cd.yml` and adds `Microsoft.Testing.Extensions.CodeCoverage` (18.12.0 is published). The conformance suite adds nothing to it, since the API runs in another process. | **JP**, diff first |
| D4 | `InvariantGlobalization` | Try it, and leave it off unless every test passes and the saving is worth having. String normalization may differ without ICU (`inferred`), which could change the lookup hash of a non-ASCII email and lock that user out. Task 7 tests exactly that. | Default |
| D5 | Compose memory limits | Propose them from the load numbers. Today only Kafka has one. | **JP**, diff first |
| D6 | `AGENTS.md` | Hand JP the text: 56 routes instead of 55, Phase 12 done, and the new test project. Splitting it into nested files is a recommendation only. | **JP** |
| D7 | Load thresholds | Fail on any 5xx, on cached reads with p95 of 10 ms or more, and on more than 2.5 GiB. Record the other latencies in the first run instead of inventing limits. | Default |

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
| 6 | Publish with and without ReadyToRun, and measure both images 10 times each: time to `/health/ready` 200, size and idle memory. Confirm that async methods are precompiled. | Sonnet `medium` | Table with medians and spread. The `Dockerfile` diff is ready, and **the work stops for D2**. |
| 7 | `InvariantGlobalization` trial, including a sign-in for a non-ASCII email created with ICU on | Sonnet `medium` | Verdict with evidence |
| 8 | `scripts/CheckDotNetCoverage.cs` and the workflow diff | Sonnet `low` | Runs on real reports, and **the work stops for D3** |

### Stage C: load

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 9 | `perf/compose.yaml`, `perf/k6/lib.js`, `clinic-reads.js`, `booking-lifecycle.js`, `signalr-fanout.js`, using the `grafana/k6` image pinned by version. Every virtual user has its own forwarded address. | Sonnet `medium` | A one-minute smoke run has 0 errors and no 429 |
| 10 | Baseline and ReadyToRun runs: idle, steady, burst, drain. Collect `k6` results, `pg_stat_statements` and `docker stats`. | Haiku `low` runs, main judges | Three steady runs, with the spread reported |
| 11 | Compose limit proposal from the numbers | Main | **Stops for D5** |

`signalr-fanout.js` needs MessagePack framing in plain JavaScript. If that takes more than a small helper, use JSON in `k6` and say so.
`PatientBooking.Benchmarks` already compares the two formats.

### Stage D: close-out

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 12 | ADR 016, `docs/deployment.md`, the `phase-13.md` results, the handoff scorecard, and the `AGENTS.md` text for JP | Sonnet `low` | Links resolve, every number names its command |
| 13 | Closing review by Astra and Neon, full gate, commit and push when JP asks, staging check, `spannercg sync`, and 2 to 3 teach-back questions | Main, Haiku `low` | CI is green and staging runs the new image |

## Risks

- CI already spends 14 minutes on tests. If the conformance suite adds more than 5, propose a split to JP.
- The dev PC may not have the memory for five containers, `k6` and an IDE. A run that swaps is thrown away, not reported.
- Two API processes and five containers must be cleaned up when a test crashes, or later runs fail on leftovers.
- Phase 12 still has the waitlist smoke test on staging open. Task 4 covers the same flow locally but does not replace it.

## Stop and ask JP

`Dockerfile`, `.github/workflows/**`, either root Compose file, `AGENTS.md`, any change to a route or contract, production deploys,
and every commit or push. A product defect found by the suite is reported with its failing test before the fix.

## Execution record

| Task | State | Evidence |
|---|---|---|
| 0 to 13 | Not started | Waiting for JP's review of this plan |
