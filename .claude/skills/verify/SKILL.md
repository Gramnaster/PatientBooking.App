---
name: verify
description: >
  Verification pipeline for this repository: build, diagnostics, antipatterns,
  tests, security (endpoint auth posture, vulnerable packages, secrets), format,
  and diff review, plus the extra checks each change type needs (smoke run,
  pending-model check, vulnerability scan). Use before calling work done, before a commit or PR, or when asked to
  verify, whether a change is ready, or which checks a change needs.
---

# Verify

Seven phases, each ending PASS, WARN, FAIL, or SKIP with evidence. A table of statuses is the
result. Phases 1 and 4 short-circuit: nothing after them means anything on code that does not
build or pass its tests. Run commands from the repo root with
`$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'` in PowerShell.

## Pick the phases

Default to all seven. Narrow only for these cases:

| Change | Phases |
|---|---|
| Feature, endpoint, auth, or pre-PR | All 7 |
| Bug fix | 1, 2, 4, 7, with a test that went red before the fix |
| Refactor | 1, 2, 3, 4, 7 |
| Package change | 1, 4, 5, 7 |
| Agent config or docs only | 7, plus confirming every referenced path exists |

Then add the extra checks the change type needs:

- **Smoke run** for routes, `Program.cs`, middleware, filters, settings, or project files:
  `dotnet run --project PatientBooking.Api`, confirm `GET http://localhost:5045/openapi/v1.json`
  returns 200 and an `[Authorize]` route returns 401 without a token, then stop
  `PatientBooking.Api.exe`.
- **Model check** for entities, configurations, or `PatientBookingDbContext`:
  `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api`.
- **Vulnerability scan** for packages (step 5).
- **Container check** for `Dockerfile` or `docker-compose.yml`: `docker compose config`
  (with `POSTGRES_USER` and `POSTGRES_PASSWORD` set, since the file requires them).

## Phase 1: Build (critical)

```sh
dotnet build PatientBooking.App.slnx
```

PASS is 0 errors and 0 warnings (warnings are errors here). On FAIL, stop, report the errors,
and hand them to `build-error-resolver` or the `build-fix` skill. If the copy step fails on a
locked file, a smoke-run `PatientBooking.Api.exe` is still running: stop it and rebuild.

## Phase 2: Diagnostics

`get_diagnostics` on the changed files or projects (the solution for cross-cutting changes).
`dotnet format` reports some rules the build does not, so Phase 6 still runs. FAIL on any error,
WARN on any new warning.

Navigator 0.15.0 cannot parse C# 15 `union`/`closed`, so it reports false CS errors in
`PatientBooking.Api.Common/Results/` and in every file that names `Outcome` or `AppError`. Those
do not count; the 0/0 build in Phase 1 is the authority for them. FAIL on any other error.

## Phase 3: Antipatterns

`detect_antipatterns` on the changed files. It flags `async void`, sync-over-async,
`new HttpClient()`, `DateTime.Now`, broad `catch (Exception)`, interpolated log messages,
missing `CancellationToken`, and tracked read-only EF queries. Compare against
`.claude/knowledge/common-antipatterns.md`. WARN on findings, FAIL on `async void` or blocking
calls.

## Phase 4: Tests (critical)

```sh
dotnet test PatientBooking.App.slnx --no-build
```

Any failure is FAIL: stop and fix the code. Read the MTP `Test run summary` block (`total`,
`failed`, `succeeded`) directly; `post-test-analyze.sh` does not parse MTP output yet. Tests
that use Testcontainers (PostgreSQL, RabbitMQ, smtp4dev) need Docker running; if Docker is down,
report those tests as not run, never as passed. `ArchitectureTests` and `DomainPropertyTests` need
no Docker and always run. `PatientBooking.Benchmarks` is not part of `dotnet test`; run it only for
a performance claim (`dotnet run -c Release --project PatientBooking.Benchmarks`).

## Phase 5: Security

1. **Auth posture:** `get_endpoint_map`. Every endpoint shows explicit authorization or
   `AllowAnonymous`. Any `unmarked` endpoint is FAIL. New routes sit under `/api` and have
   401, cross-user, and success tests (`.claude/rules/testing.md`).
2. **Packages:** `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive`.
   Every project must report no vulnerable packages.
3. **Secrets:** the diff adds no connection string, token, password, or key to any tracked
   file, `appsettings*.json` included.
4. **Hosting invariants:** if `Program.cs`, `Filters/`, `Handlers/`, or auth code changed,
   confirm `.claude/rules/security.md` and `.claude/rules/error-handling.md` still hold
   (explicit auth on every route, ProblemDetails, manual `--migrate` only).
5. For sign-in, uploads, sync, SignalR, or exports, hand the change to `security-auditor`,
   which works from `.claude/knowledge/security-vulnerability-review-catalog.md`.

FAIL on a vulnerable package, a committed secret, or an unmarked endpoint. WARN on the rest.

## Phase 6: Format

```sh
dotnet format PatientBooking.App.slnx --verify-no-changes
```

Exit 0 is PASS. Otherwise run `dotnet format PatientBooking.App.slnx`, keep its output,
and re-run Phases 1 and 4.

## Phase 7: Diff review

`git status --short` and `git diff --stat`, then read the diff for:

- Files outside the task's scope (`.vs/`, `bin/`, `obj/`, `TestResults/`, `.env*`, `secrets/`).
- Debug leftovers (`Console.WriteLine`, commented-out code) and new TODO markers.
- Line endings and encoding: LF, UTF-8 without BOM (`git diff --check` is clean).
- A `.claude/knowledge/decisions/` entry (from `template.md`) when the change makes an
  architecture or package choice.

## Fix and retry

Name the failing phase and error, make the smallest fix, re-run from Phase 1 if code changed
(otherwise from the failed phase), and repeat until every phase passes or a question needs JP.
After three failed attempts at one problem, stop and report.

## Report

```
| Phase | Result | Evidence |
|---|---|---|
| 1. Build | PASS | 0 warnings, 0 errors |
| 2. Diagnostics | PASS | 0 new |
| 3. Antipatterns | WARN | BookingServices.cs:42 DateTime.UtcNow, use TimeProvider |
| 4. Tests | PASS | 18 passed, 0 failed |
| 5. Security | PASS | 0 unmarked endpoints, no vulnerable packages |
| 6. Format | PASS | exit 0 |
| 7. Diff | PASS | scope matches, LF, no BOM |
| Extra | PASS | smoke run: OpenAPI 200, protected route 401 |

Verdict: READY FOR REVIEW (1 non-blocking warning)
```

Verdicts: **READY FOR REVIEW** (all PASS, or only WARN) or **NEEDS FIXES** (any FAIL, with the
fix for each). Name every check you skipped and why.
