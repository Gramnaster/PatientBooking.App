# Phase 12 Execution Plan: Kafka Event Streaming, Analytics & Replay

Companion to [phase-12.md](phase-12.md) and [../net11-modernization-handoff.md](../net11-modernization-handoff.md).
Where this file and `phase-12.md` disagree, this file wins. Written 2026-12-24 at `7c8236e`.

## Start here

Set the main session to Opus 5.6 at `medium` effort (`/model`, `/effort`). Read `AGENTS.md`, the handoff
index, `phase-12.md`, this file, and load `subagent-model-tiers`. Do not read other phase files unless a task
points to one.

**State (`measured` unless noted)**

- Phase 11 is live on staging and production, production migrated, 535/535 tests.
- `7c8236e` (breached-password message, NIST gaps plan) is live on staging and production (CI run
  `51520194020`, succeeded on the third attempt).
- Deploy jobs fail intermittently with `Dokploy GET compose.one: ... TimeoutError` because some GitHub runner
  IPs cannot open TCP to the VPS (`net-probe` runs `51016245204` and `51531221556`: 4 of 24 runners). The VPS
  `DOCKER-USER` chain is empty, so the drop is likely upstream (`inferred`). Re-running the failed job gets a
  new runner.
- Email moved from SendGrid to Resend on staging and production (`EMAIL_SETTINGS_*` in Dokploy).
- The staging waitlist smoke test is still unrun. JP moved it into Phase 12 (Task 13).
- `docs/nist-password-gaps-plan.md` is a plan only and is not part of Phase 12.
- The working tree holds JP's uncommitted tooling and governance changes (`.claude/`, `.agents/`, `.codex/`,
  `AGENTS.md`, `.dockerignore`, `scripts/*review*`, two hunks in the handoff index). Never stage or edit them.
- External reviews (checked 2026-12-24): only Astra is eligible, and only for `critical` work. Neon is held.
  Resets: Astra 2026-12-26 23:57 UTC, Neon 2026-12-27 00:38 UTC. A `critical` panel needs both, so code can be
  written now but the reviewed tasks cannot pass before the later reset.
- VPS with both environments running: 7.8 GiB total, 6.0 GiB available, no swap (`free -h`).
- `aspire start` and `docker build` fail on the dev PC behind its TLS proxy (`measured` in Phase 11). Use CI and
  staging for those proofs.

## Success criteria

1. A booking transition commits its event row in the same transaction, including while Kafka is stopped.
2. Redelivery and replay leave `ClinicDailyMetrics` identical, and no event counts twice.
3. No event, log line, or header carries PII.
4. The 55 existing operations are unchanged. The endpoint map reports 56 routes, 0 unmarked.
5. The app boots and takes bookings with Kafka down or not configured.
6. `email-delivery` and the Phase 11 RabbitMQ workflow are unchanged and their tests pass.
7. The `phase-12.md` verification gate passes, or each skipped step is named with its reason.

## Corrections to `phase-12.md`

The spec predates Phases 9 to 11.

| Spec says | Do this instead |
|---|---|
| `Verify.XunitV3` in the gate | Plain xUnit `GoldenFile.cs` (Verify was dropped in Phase 9) |
| `Dapper.AOT` range scan | Raw `Npgsql`, as `ClinicReadStore` does (Dapper.AOT was dropped) |
| `IOutboxWakeUp.NotifyKafka()` | Does not exist. The port has only `NotifyRabbitMq()`; add it |
| Root `docker-compose.yml` only | `docker-compose.staging.yml` needs Kafka too |
| `Testcontainers.Redis` | Correct as is, already pinned at 4.17.0 and used for Valkey |

Already in place (`measured`): `OutboxMessage.Transport`, `MessageKey`, `TraceParent`; the RabbitMQ dispatcher
claims only `"Transport" = 'RabbitMq'`, so Kafka rows are safe beside it.

## Decisions

D1 and D3 need JP before the task that depends on them. The rest are defaults.

| # | Topic | Resolution |
|---|---|---|
| D1 | Retention against offset-0 replay | The spec bounds retention to 168 h, then rebuilds metrics from offset 0. After 7 days that rebuild silently loses history. Recommended: `retention.ms=-1` on `patientbooking.booking-events` with `retention.bytes` 1 GiB. Alternative: keep 168 h and replay only dates inside the window. |
| D2 | VPS memory | Staging and production each gain a JVM with `-Xmx512M`. The 6.0 GiB available fits both (`inferred`). Run both, set a container memory limit, and check `docker stats` after the staging deploy. |
| D3 | SLA rule (spec leaves it open) | Recommended: alert when a clinic's average wait over the last 15 minutes exceeds 30 minutes, at most once per window. Both values in config. |
| D4 | Kafka not configured | With no `ConnectionStrings:kafka`, register no producer, consumer, or dispatcher. Events are still staged. A push to `master` auto-deploys staging, so this keeps it working before compose changes. |
| D5 | Ordering | Consumers must not depend on order. Parallel `SKIP LOCKED` dispatchers can reorder events of one clinic. |
| D6 | `DateUtc` | The UTC date of `occurredAtUtc`, so replay needs nothing but the event. |
| D7 | Wait and revenue | `waitTimeSeconds` on `consultation-started` is start minus `CheckedInAtUtc`. `feeTotal` is the sum of `BookingLineItem.Price`, counted as revenue on `completed`. |
| D8 | History before Phase 12 | No backfill. Metrics start at deploy. |
| D9 | Analytics range | `from <= to`, at most 366 days, else `validation-failed`. |
| D10 | ADR number | `015`. |

## Tasks

Main session: Opus 5.6 `medium` (`high` for Task 2). One coder at a time in this repo. Coders use `Edit`/`Write`,
run build, format, and focused tests only, and return real output. Set `model` and `effort` on every Agent call,
and tell each worker not to spawn agents or call provider CLIs.

| Work | Review before the re-check |
|---|---|
| Tasks 3 to 6 (schema, public contract, transactions) | Inline spec check, Sonnet `medium` quality review, then a `critical` panel per stage |
| Other coder tasks | Inline spec check and a Sonnet `medium` quality review |
| After review fixes | One Haiku `low` re-check of the affected build and tests |

While a reviewer is unavailable, finish the code and tests, keep it uncommitted, and record what is pending.

### Stage A: facts and design

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 0 | Preflight: `git status`, staging and production `/health/ready`, Docker running | Haiku `low` | Values reported |
| 1 | Package spike: check `Aspire.Hosting.Kafka`, `Aspire.Confluent.Kafka`, `Confluent.Kafka`, `Testcontainers.Kafka` versions are published; pin centrally; one produce/consume against `apache/kafka:4.4.0` in Testcontainers; confirm the native `librdkafka` loads on the `Dockerfile` runtime image (CI proves this) | Sonnet `medium` | Restore 0 warnings, 0 vulnerable, round trip passes |
| 2 | Settle D1 and D3 with JP. Write the event contracts, table DDL, and consumer transaction on one page, then run the `critical` review panel on it | Opus `high` (main) | Verdict recorded here |

### Stage B: write side (risk: schema, public contract)

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 3 | Six zero-PII event contracts, JSON Schemas under `docs/schemas/booking-events/`, `[JsonSerializable]`, staging inside each transition (`BookingPlacement`, `BookingCancellation`, `CheckInBooking`, `StartConsultation`, `CompleteBooking`, `MarkNoShow`). Find every booking-creating path, including waitlist accept and idempotent replay | Sonnet `high` | Schema and no-PII tests pass; a replayed request stages no second event |
| 4 | `ClinicDailyMetrics`, `ProcessedKafkaEvent`, migration `AddKafkaAnalyticsReadModels` (convert to LF) | Sonnet `high` | Additive SQL shown to JP; no pending model changes |
| 5 | `NotifyKafka()`, idempotent producer, `KafkaOutboxDispatcher`, config switch from D4, `PatientBooking.Kafka` activity source | Sonnet `high` | Rows flush after a broker restart; app boots with no Kafka config |

### Stage C: read side

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 6 | `ClinicAnalyticsProjectorWorker`: claim first, `unnest` upsert, commit offsets after the DB commit, push `ClinicKpiTickDto` after both | Sonnet `high` | Duplicate, multi-batch, and offset-0 replay tests give identical rows |
| 7 | `ClinicSlaMonitorWorker` and `ClinicSlaAlertDto` per D3; update `docs/realtime.md` | Sonnet `medium` | Breach test reaches `admins` over MessagePack |
| 8 | `GET /api/clinic/{clinicId}/analytics` slice and endpoint, `AdminOrEmployee` | Sonnet `medium` | Another clinic's employee is refused; OpenAPI check passes at 56 |

### Stage D: hosting, proof, delivery

| # | Task | Model / effort | Done when |
|---|---|---|---|
| 9 | AppHost Kafka with UI (no `WaitFor`), optional dev compose; prepare the diffs for both deploy compose files and **stop for JP's approval** | Sonnet `medium` | `docker compose config --quiet` passes for both |
| 10 | Remaining integration tests from `phase-12.md` item 6 | Sonnet `high` | All six scenarios pass |
| 11 | ADR 015, `docs/deployment.md`, handoff index, `phase-12.md` results (give `AGENTS.md` text to JP, do not edit it) | Sonnet `low` | Links resolve |
| 12 | Full gate, one owner, once after fixes. The suite takes about 15 minutes, so run it in the background. Then the `critical` panel on the diff | Haiku `low`, then main | Gate green, panel complete |
| 13 | Commit, push, verify staging. Run the waitlist smoke test (`artifacts/staging_waitlist_smoke.py`, gitignored; its one attempt got 401) and an analytics smoke. Production deploy and `--migrate` wait for JP | Main; JP for credentials and approval | Staging proven, or each gap named. If a deploy job times out on `compose.one`, re-run the failed job |

## Execution record

| Task | State | Evidence |
|---|---|---|
| 0 | Done, one gap | HEAD `ad97baf`, Docker 29.10.2, packages published, production `/health/live` and `/health/ready` both 200 (`measured`, 2026-12-24). The staging host is not named in the repo, so it was not checked. |
| 1 | Done, one gap | Confluent.Kafka and librdkafka 2.16.0. Restore clean, 0 vulnerable packages, build 0/0, round trip 1/1, format exit 0, OpenAPI file unchanged (`measured`). Running `ldd` in the runtime image was denied by permissions, so loading there is still for the image build to prove. |
| 2 | Done, local defaults | [phase-12-design.md](phase-12-design.md) holds the design and the Opus verdict. Astra, Neon and Opus reviewed the later code on 2026-12-24, and the findings were fixed. JP delegated D1 and D3 as local defaults on 2026-12-26 and approved both for every environment on 2026-12-27. |
| 3 | Done, reviewed | `measured`: contract and staging tests pass within a 24-test run with the migration tests, 0 failed. Waitlist, RabbitMQ dispatcher, architecture and PostgreSQL parity tests: 133 total, 0 failed. `WaitlistWorkflowTests.CancelBooking_TwoPatientsWaiting_OffersOldestAndAcceptBooksTheSlot` failed once earlier (Conflict), then passed 10/10 and 3/3. Timing is the inferred cause, unproven. `Booking*` tests: 125/125 on the final code. |
| 4 | Done, reviewed | `measured`: migration `20261224123005_AddKafkaAnalyticsReadModels` runs Up, Down and Up over 20,020 outbox rows, and both claim queries use the new index. No pending model changes. Debug build 0 warnings, 0 errors. Format check exit 0. SQL for JP: `artifacts/phase-12/up.sql` and `down.sql` (gitignored). `dotnet ef` needed a dummy `ConnectionStrings__PatientBookingDbConnectionString` for the process, because the local value did not parse. |
| 5 | Done, reviewed | Dispatcher, topic provisioner and startup switch. `KafkaOutboxDispatcherTests`, `KafkaPipelineTests` and `KafkaStartupTests` pass. |
| 6 | Done, reviewed | Projector 9/9 and the store tests pass. The two-worker test passed 300 of 300 repeats after a test readiness fix. |
| 8 | Done, reviewed | Analytics endpoint. 56 routes, 0 unmarked. |
| 9 | Done, one gap | JP approved the Kafka service for both Compose files on 2026-12-27. `aspire start` was not run. |
| 10 | Done | Fault, crash, rebalance, replay and SLA scenarios pass. See [phase-12.md](phase-12.md). |
| 11 | Done | ADR 015, deployment, realtime and phase docs. The agent-instructions wording goes to JP. |
| 12 | Done | Builds, format and OpenAPI pass. Full suite 664 of 664 on 2026-12-26. No C# changed afterwards. |
| 7 | Done, reviewed | `ClinicSlaMonitorWorker` and `ClinicSlaAlert`: average wait over 30 minutes in the trailing 15, one alert per clinic and window. Monitor tests 9/9, window tests 8/8. |
| 13 | Done, one gap | `measured`, 2026-12-27: commit `b9c693e`, CI run `52077627788` with 664 of 664, staging and production deployed. Production was backed up with `pg_dump` and migrated by hand. Analytics smoke on staging: a booking and its cancellation both reached the endpoint, a repeated request counted once, consumer lag 0. The waitlist smoke is still open. It needs a patient login, because an admin gets 403 on the patient routes. No booking event has gone through Kafka on production yet. |

### Pending checks and decisions

1. Done on 2026-12-27: JP approved the retention (D1), no time limit and 1 GiB per partition.
2. Done on 2026-12-27: JP approved the SLA limit and window (D3), 30 minutes over 15 minutes.
3. Done on 2026-12-27: JP approved the Compose change, and it is applied to both files.
4. On a machine that can restore packages inside Docker: `docker build -t patientbooking-api:verify .`, the clean Linux SDK build and an `aspire start` smoke run.
5. Rehearse the `docs/deployment.md` runbook on staging, including the metrics backup and restore.
6. Done on 2026-12-26: one fully green suite run.
7. Done on 2026-12-26: Astra and Neon reviewed the final code diff and Opus returned HANDOFF. See [phase-12.md](phase-12.md).
8. Done on 2026-12-27: JP approved one replica.

## Stop and ask JP

Deploy compose changes, production deploy, production migration, any change to an existing route or contract,
and governance or CI files. CI changes for Kafka would need an explicit assignment.

## Paste into the new chat

> Execute Phase 12 from `docs/net11-modernization/phase-12-tasks.md`, starting at Task 0. Use
> `/subagent-model-tiers`. Ask me D1 and D3 before Task 3. You may edit source for this phase. Commit and push to
> master only when the gate and required reviews pass.
