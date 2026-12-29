# ADR-016: Black-box conformance suite, ReadyToRun image and a local k6 baseline

## Status

Accepted (2026-12-29, Phase 13). Production waits for JP's approval.

## Context

The tests up to Phase 12 ran the API in process. That cannot show what a client sees from the built API, and it has no
client address, so it cannot prove the `X-Forwarded-For` rules. The API also had no measured cold start, load behaviour
or memory figure for the whole stack. Production shares a 2 vCPU VPS with staging and other apps, so memory and load
testing both matter there.

The plan is in [phase-13-tasks.md](../net11-modernization/phase-13-tasks.md).

## Decision

### 1. A conformance suite in its own project

`PatientBooking.ConformanceTests` references no production project. It starts the built API as a separate Production
process and talks to it over HTTP, SignalR, PostgreSQL and Kafka. It has 100 tests (CI run `52467059437`).

### 2. ReadyToRun for `linux-x64`, not Native AOT

The `Dockerfile` publishes with `-r linux-x64 --self-contained false -p:PublishReadyToRun=true`. Restore must get the same
RID and property, because publish runs with `--no-restore` and needs the compiler package that restore downloads. Tiered
JIT and Dynamic PGO stay on, so hot methods are still recompiled under load. Native AOT was not chosen.

Measured on the dev PC, 10 alternating runs each, median (min to max). Unrelated containers were restarting during the
trial.

| | Without ReadyToRun | With ReadyToRun |
|---|---:|---:|
| `docker start` to ready | 4220 ms (3906 to 4793) | 2939 ms (2723 to 3594) |
| First login | 277 ms | 187 ms |
| Idle RSS | 229 MiB | 239 MiB (+4%) |
| Idle PSS | 175 MiB | 178 MiB |
| Methods JIT-compiled by ready | 20,483 | 6,436 |
| Image, published for `linux-x64` | 482 MB | 539 MB |

The previous `Dockerfile` published without a RID, and its image was about 585 MB because it carried every `runtimes/`
folder. So the new image is smaller than the one it replaces, though ReadyToRun itself adds size.

### 3. `InvariantGlobalization` stays off

A decomposed `é` typed for an account stored with a composed one signs in with ICU and gets 401 without it. Registering
that form also creates a second account. Registration accepts only ASCII emails today, so the trial needed a changed test
build (`measured`, Task 7). Startup and memory were about the same either way.

### 4. Coverage summary with no minimum

`Microsoft.Testing.Extensions.CodeCoverage` 18.12.0 is referenced by `PatientBooking.Api.Tests` only. It is under a
Microsoft license and is used only in tests. CI runs Api.Tests as its own step, because the conformance app rejects
`--coverage`. [scripts/CheckDotNetCoverage.cs](../../scripts/CheckDotNetCoverage.cs) reads that one report and prints a
table. It enforces no threshold. CI run `52467059437` showed 93.8% lines (7036/7498) and 82.4% branches (1854/2250).

### 5. A k6 rig in `perf/`, run locally

[perf/README.md](../../perf/README.md) describes it. It never runs on the VPS, because production shares that machine.

The runs below used `python perf/run.py` on the dev PC (24 threads), with phases of 10 s idle, 45 s steady, 20 s burst
and 15 s drain per script. Clinic reads ran at 200/s steady and 600/s burst. The booking lifecycle used 10 and 50 users.
Summaries are in `perf/results/`, which git ignores. Run `20261229T060958Z` is the baseline, without ReadyToRun and
without the email dispatcher fix. Runs `20261229T064644Z`, `20261229T065657Z` and `20261229T070655Z` have both. The
baseline image also predates the later auth and error fixes. Ranges are min to max of the three runs.

| Result | Value (`measured`) |
|---|---|
| 5xx and 429 responses | 0 in every run |
| Cached clinic read p95, `clinic-reads` | 0.61 to 0.72 ms |
| Highest five-service memory sum | 1225 MiB, against a 2.5 GiB budget |
| Booking backlog drain after the burst | 134 to 139 s. The baseline had 1,064 rows left when the 300 s wait ended. |
| Per-container peaks | api 313 MiB (baseline 333), postgres 326, rabbitmq 217, kafka 492, valkey 8 |
| Login p50 in the 50-user burst | about 2 s |

Login is slow there because password hashing is CPU-bound by design. Reads and writes stayed fast. A real 2 vCPU VPS
would be slower (`inferred`). A drain faster than about 16 rows/s would need a reused publisher channel, which is not
needed now (`inferred`).

### 6. Compose memory limits

`docker-compose.yml` and `docker-compose.staging.yml` set these limits:

| Service | Limit |
|---|---|
| api | 768 MiB |
| postgres | 768 MiB |
| valkey | 256 MiB |
| kafka | 1 GiB (already set) |
| rabbitmq | none |

RabbitMQ has no limit on purpose. A limit recreates the container, which changes its node name and can start an empty
broker. See
[Check the node name before recreating `rabbitmq`](../deployment.md#check-the-node-name-before-recreating-rabbitmq).

Run `20261229T071716Z` used these limits and held the API to 2 CPUs (`PERF_API_CPUS=2`), like the VPS. The limits held: no
container was killed or restarted, and the peaks were api 292 MiB, postgres 353, rabbitmq 214, kafka 486 and valkey 4.

The same run failed one latency check. In the booking script, cached reads had a p95 of 303 ms against the 10 ms limit,
which was set for the dev PC without a CPU cap. Their p50 stayed at 0.6 ms. The likely cause (`inferred`) is 40 users
signing in at once as the burst starts: hashing their passwords fills both CPUs for about 5 seconds and every other
request waits. There were no 5xx and no 429. A login surge on the VPS would slow the whole API the same way. The rate limiter counts per address, so
it does not stop a surge from many addresses. A cap on concurrent password checks would, and is left as follow-up work.

## Consequences

### Positive

- A new operation fails the suite until someone classifies it for authorization.
- The API is ready about 1.3 s sooner on the dev PC.
- Load numbers can be repeated from a script.

### Negative

- CI takes longer. In run `52467059437` the Api tests took 16m 12s and the conformance suite 3m 49s.
- The `Dockerfile` is tied to `linux-x64`.
- A container that passes its limit is killed. RabbitMQ has no such cap.
- Load figures come from the dev PC and say little about VPS latency.

### Mitigations

- The two container suites run as separate CI steps.
- [deployment.md](../deployment.md#phase-13-readytorun-image-and-memory-limits) lists the checks and the rollback.

### Alternatives considered

- **`WebApplicationFactory` for conformance.** It needs a reference to the API and has no client address.
- **Native AOT.** Not chosen, so that Tiered JIT and Dynamic PGO stay available.
- **A coverage minimum.** Left out until there is a reason to pick a number.
- **Load tests on the VPS.** They would compete with production.
