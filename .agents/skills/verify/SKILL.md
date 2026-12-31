---
name: verify
description: >
  Verification pipeline for this repository: build, diagnostics, antipatterns, tests,
  security, format and diff review, plus extra checks per change type. Use before calling
  work done, before a commit or PR, or when asked whether a change is ready.
---

# Verify

Seven phases, each PASS, WARN, FAIL or SKIP with evidence. Phases 1 and 4 short-circuit: nothing
after them means anything on code that does not build or pass tests. Run from the repo root with
`$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'`.

`RepoGuardrailTests` and `ArchitectureTests` are zero-Docker gates for endpoint metadata,
banned packages and source calls, slice shape, layering and agent-file hygiene.

## Pick the phases

| Change | Phases |
|---|---|
| Feature, endpoint, auth, or pre-PR | All 7 |
| Bug fix | 1, 2, 4, 7, with a test that went red first |
| Refactor | 1, 2, 3, 4, 7 |
| Package change | 1, 4, 5, 7 |
| Config or docs only | 7, plus `RepoGuardrailTests` |

Extra checks by change type:

- **Smoke run** (routes, `Program.cs`, middleware, filters, settings, project files):
  `dotnet run --project PatientBooking.Api`, confirm
  `GET http://localhost:5045/openapi/v1.json` is 200 and a protected route is 401 without a
  token, then stop `PatientBooking.Api.exe`.
- **Model check** (entities, configurations, `PatientBookingDbContext`):
  `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api`
- **Vulnerability scan** (packages): phase 5.
- **Container check** (`Dockerfile`, `docker-compose.yml`): `docker compose config --quiet`,
  with `POSTGRES_USER`, `POSTGRES_PASSWORD`, `VALKEY_PASSWORD`, `API_IMAGE` and
  `TRUSTED_PROXY_CIDR` set to throwaway validation-only values, never real secrets.

## Phases

1. **Build (critical):** `dotnet build PatientBooking.App.slnx`. PASS is 0 errors, 0 warnings.
   On FAIL use the `build-fix` skill. A locked-file copy error means the smoke-run
   `PatientBooking.Api.exe` is still running.
2. **Diagnostics:** `get_diagnostics` on changed files. FAIL on errors, WARN on new warnings.
   Navigator 0.15.0 cannot parse C# 15 `union`/`closed`, so ignore its CS errors in
   `PatientBooking.Api.Common/Results/` and files naming `Outcome`/`AppError`; the build decides.
3. **Antipatterns:** `detect_antipatterns` on changed files, compared with
   `docs/knowledge/common-antipatterns.md`. FAIL on `async void` or blocking calls, else WARN.
4. **Tests (critical):** `dotnet test PatientBooking.App.slnx --no-build`. Read the MTP
   `Test run summary` (`total`, `failed`, `succeeded`); `post-test-analyze.sh` does not parse it.
   Testcontainers tests need Docker: if it is down, report them as not run, never as passed.
   Run Benchmarks only to support a performance claim.
5. **Security:**
   - `get_endpoint_map` with file filter `PatientBooking.Api\` (one backslash): any `unmarked`
     route in that scope is FAIL; test fixtures outside it are unmarked on purpose. New routes
     have 401, cross-user and success tests.
   - `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive`: nothing.
   - The diff adds no secret to a tracked file, `appsettings*.json` included.
   - Auth, `Program.cs`, `Filters/` or `Handlers/` changes still satisfy
     `.claude/rules/security.md` and `.claude/rules/error-handling.md`.
   - Sign-in, uploads, sync, SignalR or exports: hand to `code-reviewer` with
     `docs/knowledge/security-vulnerability-review-catalog.md`.

   FAIL on a vulnerable package, committed secret or unmarked route; WARN on the rest.
6. **Format:** `dotnet format PatientBooking.App.slnx --verify-no-changes`. Otherwise format,
   keep the output, and re-run phases 1 and 4.
7. **Diff review:** `git status --short -uall`, `git diff --stat HEAD`, `git diff --check HEAD`,
   then read the full `git diff HEAD` (staged and unstaged) and each in-scope untracked file,
   which no diff shows. Look for out-of-scope files (`bin/`, `obj/`, `.env*`), debug leftovers,
   new TODOs, non-LF or BOM (untracked files too), and a missing `docs/decisions/` entry for an
   architecture or package choice.

## Fix and retry

Name the failing phase, make the smallest fix, re-run from phase 1 if code changed. After three
failed attempts at one problem, stop and report.

## Report

```
| Phase | Result | Evidence |
|---|---|---|
| 1. Build | PASS | 0 warnings, 0 errors |
| ... | ... | ... |
| Extra | PASS | smoke run: OpenAPI 200, protected route 401 |

Verdict: READY FOR REVIEW
```

One row per phase. Verdicts: **READY FOR REVIEW** (PASS or WARN only) or **NEEDS FIXES** (any
FAIL, with the fix). Name every skipped check and why.
