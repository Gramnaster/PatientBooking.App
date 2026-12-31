# Context Audit & Code-Over-Prose Enforcement Handoff (`PatientBooking.App`)

Adapted from `@poteto`'s agent-context audit methodology for consumer-tier multi-agent workflows:
1. Separate **hot context** (auto-loaded root instructions, always-on `.claude/rules/`, skill/agent catalogs injected into every system prompt) from **cold docs** (`docs/decisions/`, `docs/deployment.md`, `docs/realtime.md`, `docs/net11-modernization/`).
2. Convert mechanically enforceable prose rules into deterministic zero-Docker tests **first** (Phase 1).
3. Prune empirically unused skills/agents (verified via local transcript telemetry), remove stale drafts/handoffs, shrink `.claude/rules/` to irreducible judgment calls, and produce a proposed `AGENTS.md` diff + full before/after scorecard (Phase 2).
4. **Never** run synthetic multi-replicate LLM ablations, and **never** delete rare high-severity security/deploy guardrails or cold architectural ADRs.

---

## Pre-Measured Baseline (2026-12-31, Zero-Token Local Audit)

Measured across `PatientBooking.App` on disk and the **60 most recent PatientBooking transcripts** (out of 249 total across Claude Code `187`, Codex `28`, and T3 `34`):

### Byte Inventory (Tracked Agent-Facing Files)

- **Root instructions (`HOT_ROOT`):** 4 files, `24,462 B` (`AGENTS.md` `21,796 B`, `MEMORY.md` `2,472 B`, `CLAUDE.md` `96 B`, `GEMINI.md` `98 B`).
- **`.claude/rules/` (`HOT_OR_SCOPED_RULE`):** 12 files, `42,181 B`:
  - **5 `alwaysApply: true` (`13,885 B` loaded every single turn):** `agents.md` (`3,985 B`), `workflow.md` (`2,904 B`), `git-workflow.md` (`2,565 B`), `hooks.md` (`2,219 B`), `priorities.md` (`2,212 B`).
  - **7 `paths:` scoped (`28,296 B`):** `architecture.md` (`6,563 B`), `coding-style.md` (`4,558 B`), `security.md` (`4,239 B`), `performance.md` (`3,759 B`), `error-handling.md` (`3,718 B`), `testing.md` (`3,044 B`), `packages.md` (`2,415 B`).
- **Repo skills (`.claude/skills/` + byte-identical `.agents/skills/`):** 30 tracked files (11 skills x 2 mirrors), `189,854 B`.
- **Repo agents (`.claude/agents/`, `.codex/agents/`, `.agents/agents/`, `.gemini/agents/`):** 24 tracked files, `47,289 B`.
- **Stale tracked handoffs & stage drafts:** `.claude/handoff.md` (`9,603 B`, dated 2026-08-17), `.codex/handoff.md` (`4,011 B`, dated 2026-08-29), `00-Recreate-v2.stage.md` (`194,028 B`, .NET 10 MVC draft whose canonical copy lives in Obsidian Vault).

### Transcript Telemetry (Last 60 Sessions)

- **Repo skill invocations (Skill tool):** `verify` = **15x**. All other 10 repo skills (`tutorial-author`, `ef-core`, `minimal-api`, `workflow-mastery`, `aspnet-auth`, `aspnet-testing`, `wrap-up`, `audit-usage`, `checkpoint`, `dream-pass`) = **0x** (`opened = 0`).
- **Subagent invocations (`subagent_type`):** `general-purpose` = **86x**, `code-reviewer` = **5x**, `web-fetch` = **2x**. All other 10 custom agents (`api-designer`, `build-error-resolver`, `devops-engineer`, `dotnet-architect`, `ef-core-specialist`, `performance-analyst`, `refactor-cleaner`, `security-auditor`, `test-engineer`, `scout`) = **0x**.
- **Stale handoffs:** `.claude/handoff.md` and `.codex/handoff.md` = **0x opened**.

---

## Hard Safety & Governance Fence (Applies to ALL Phases)

1. **NEVER modify protected governance/hook/local files:** `AGENTS.md`, `.claude/settings.json`, `.claude/settings.local.json`, `.agents/hooks.json`, `.codex/hooks.json`, `.codex/config.toml`, `.claude/hooks/*`, `.agents/hooks/*`, `.codex/hooks/*`, or `.github/workflows/ci-cd.yml`. All are protected by `pre_tool_guard.py` and reserved for explicit human review.
2. **NEVER delete cold architectural/operational docs:** keep `docs/decisions/*`, `docs/deployment.md`, `docs/realtime.md`, `docs/net11-modernization*`, `docs/openapi/*`, `docs/schemas/*`, and `docs/knowledge/*` intact.
3. **NEVER delete rare high-severity guardrails:** keep Data Protection key-ring persistence, 404-not-403 cross-tenant isolation, global rate-limiter floor, no-PII logging, manual `--migrate`, `user-secrets` policy, and `security-vulnerability-review-catalog.md` references.
4. **NEVER lose unique authored content:** `tutorial-author` exists nowhere else on disk; move ONE clean copy to cold storage (`docs/archive/tutorial-author/`) before removing the two hot skill mirrors (`.claude/skills/tutorial-author` and `.agents/skills/tutorial-author`).
5. **Zero-Docker verification:** Docker Desktop may be paused. All new guardrail tests MUST run with zero Docker dependencies and pass alongside `ArchitectureTests`, `dotnet format --verify-no-changes`, `dotnet build`, `scripts/check_openapi.py`, and `.agents/hooks/test_pre_tool_guard.py`.
6. **Code quality bar:** Respect `.editorconfig` and `Directory.Build.props` (`AnalysisMode=All`, `TreatWarningsAsErrors=true`, `MA0051` <= 120 lines / 80 statements per method, `CA1515`, `TestContext.Current.CancellationToken`, plain xUnit `Assert.*`, LF line endings, no BOM).

---

## Phase 1: Enforce Mechanically Checkable Prose Rules in Code

**Goal:** Convert every mechanically enforceable rule currently living only in `.claude/rules/*.md`, `AGENTS.md`, `MEMORY.md`, or `.claude/skills/` into deterministic zero-Docker xUnit tests in a new `PatientBooking.Api.Tests/RepoGuardrailTests.cs` (and small helper if needed to stay well within `MA0051`), without deleting any prose yet.

### Required Guardrail Tests in `PatientBooking.Api.Tests.RepoGuardrailTests`

1. **Mapped Minimal API Endpoint Auth & Metadata Contract** (zero Docker, no DB/Valkey/RabbitMQ connections):
   - Build a minimal `WebApplication` via `WebApplication.CreateBuilder()`, register/map every `IEndpoint` via `ApiModule.MapApi()` (or invoke `MapEndpoints()` on a minimal builder — handle whatever minimal services `MapApi()` needs without touching external infra), and inspect every `RouteEndpoint` from `EndpointDataSource`:
     - Every mapped `IEndpoint` route carries explicit `IAuthorizeData` OR `IAllowAnonymous` (0 unmarked routes — enforces `AGENTS.md`, `security.md`, `architecture.md`, `minimal-api`).
     - Every mapped `IEndpoint` route carries `EndpointNameMetadata` (non-empty `.WithName`), `IEndpointSummaryMetadata` (non-empty `.WithSummary`), and `ITagsMetadata` (non-empty `.WithTags`).
     - Every route has a literal route pattern starting with `/api/` (or matching existing `IEndpoint` paths) and unique operation name.
   - Include a positive-control unit test proving an unmarked endpoint (or one using a policy-builder lambda without `IAuthorizeData`) is caught by the same inspection helper!

2. **Banned Packages & Central Build Governance:**
   - Parse `Directory.Packages.props` and every `.csproj` listed in `PatientBooking.App.slnx`:
     - Fail if any banned package is referenced: `MediatR`, `AutoMapper`, `FluentAssertions`, `MassTransit`, `Swashbuckle.AspNetCore`, `Microsoft.EntityFrameworkCore.InMemory`, `Microsoft.EntityFrameworkCore.Sqlite`, `Moq`, `NSubstitute`, `FakeItEasy`, `TngTech.ArchUnitNET.xUnitV3`, `Aspire.AppHost.Sdk`.
     - Fail if any `.csproj` puts a `Version` attribute or `<Version>` element on `<PackageReference>` (enforces Central Package Management).
     - Fail if any `.csproj` duplicates `<TargetFramework>`, `<LangVersion>`, `<Nullable>`, or `<TreatWarningsAsErrors>` already centralized in `Directory.Build.props`.

3. **Production Runtime / Security / EF Static Guardrails:**
   - Scan production `.cs` source files (`PatientBooking.Api`, `PatientBooking.Api.Application`, `PatientBooking.Api.Common`, `PatientBooking.Api.Domain`, `PatientBooking.Api.Infrastructure`, `PatientBooking.ServiceDefaults`, excluding `Migrations/`, `bin/`, `obj/`), ignoring comments and string literals (via a clean, unit-tested comment/string stripper helper so comments like `// without an IDistributedCache` never false-positive!):
     - No `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow` (enforce `TimeProvider`).
     - No `new HttpClient(` (enforce `IHttpClientFactory`).
     - No `EnableRetryOnFailure(` (breaks explicit `BeginTransactionAsync`).
     - No `EF.Functions.ILike(` (breaks nondeterministic ICU collation on `Clinic.Name`).
     - No `AllowAnyOrigin(` in CORS setup.
     - No `IMemoryCache` or `IDistributedCache` injected/used in `PatientBooking.Api.Application` (enforce `HybridCache`).
   - Add unit tests proving both clean code passes (including comments/strings mentioning those tokens) and real violating snippets are caught.

4. **Vertical Slice Application Shape:**
   - Inspect `PatientBooking.Api.Application` and `PatientBooking.Api` via reflection / ArchUnitNET:
     - Every class whose name ends with `Handler` under `PatientBooking.Api.Application.Features.*` is `public` and `sealed`, and exposes a `HandleAsync` method whose last parameter is `CancellationToken`.
     - No type under `PatientBooking.Api.Application.Features.*` ends with `Service` (prevents reintroducing per-area services).
     - Every class/record ending with `Request`, `Response`, or `Dto` under `PatientBooking.Api.Application.Features.*` or `PatientBooking.Api.Features.*` is `sealed`.

5. **Agent Config Mirror & Path Hygiene:**
   - Verify `.claude/skills/` and `.agents/skills/` contain the exact same set of relative file paths and byte-identical contents.
   - Verify every concrete relative file path referenced in `.claude/rules/*.md` and `MEMORY.md` (excluding template placeholders with `<...>` or `*` or `phase-N` or external URLs/commands) resolves to an existing file or directory inside the repo. Add a unit test for the path-extractor helper.

### Phase 1 Exit Criteria
- `RepoGuardrailTests` passes cleanly with zero Docker, including positive controls for every scanner/rule.
- Zero warnings/errors on `dotnet build`, `dotnet format --verify-no-changes`, `scripts/check_openapi.py`, `test_pre_tool_guard.py`, and `ArchitectureTests`.
- No prose/skills/agents deleted yet in Phase 1.

---

### Phase 1 Status (2026-12-31): implemented, awaiting workflow gate and review

- The dual-verb rule from the Settled Decision is in `RepoGuardrailRules.HandlerAndServiceViolations`, with positive and negative controls in `RepoGuardrailTests`. Both delete handlers are unchanged.
- Measured: test project build 0 warnings; `RepoGuardrailTests` 74/74; `ArchitectureTests` 47/47; `test_pre_tool_guard.py` 28 OK; `check_openapi.py` passed (56 operations); `dotnet format --verify-no-changes` on the two edited files printed nothing.
- Not run here: full-solution build and format (the workflow gate runs them).
- No prose, skills or agents deleted.

## Phase 2: Prune Dead Prose, Unused Skills/Agents & Produce Scorecard + `AGENTS.md` Proposal

**Goal:** Now that Phase 1's executable tests enforce the mechanical rules, remove empirically dead files, shrink `.claude/rules/` to irreducible judgment calls, update `MEMORY.md`, and emit `docs/context-audit/audit-report.md` plus `docs/context-audit/proposed-AGENTS.md` for JP's review (never editing protected `AGENTS.md`).

### Required Changes in Phase 2

1. **Delete stale tracked drafts & handoffs:**
   - Delete `.claude/handoff.md` (2026-08-17 stale session note).
   - Delete `.codex/handoff.md` (2026-08-29 stale session note).
   - Delete `00-Recreate-v2.stage.md` (194 KB .NET 10 MVC draft; canonical `00-Recreate-v2.md` lives in Obsidian Vault).

2. **Prune unused repo skills (keeping `.claude/skills/` and `.agents/skills/` 100% byte-identical):**
   - **Archive** ONE copy of `tutorial-author` (`SKILL.md` + 4 files in `references/`) to `docs/archive/tutorial-author/`, then delete `.claude/skills/tutorial-author/` and `.agents/skills/tutorial-author/`.
   - **Delete** the 8 unused, redundant repo skills (0x invoked in 60 sessions) from BOTH `.claude/skills/` and `.agents/skills/`: `audit-usage`, `checkpoint`, `dream-pass`, `wrap-up`, `workflow-mastery`, `aspnet-testing`, `aspnet-auth`, `ef-core`.
   - **Keep & tighten** the 2 repo-specific override skills in BOTH `.claude/skills/` and `.agents/skills/` (byte-identical):
     - `verify` (15x invoked — trim any sections redundant with `RepoGuardrailTests`, keep the 7-phase report format and extra checks).
     - `minimal-api` (intentional override of global `minimal-api` — trim from `6.8 KB` to `<= 3.0 KB` keeping only non-enforced repo conventions like `ThrowOnBadRequest = false`, `CustomizeProblemDetails`, XML-doc `internal` caveat, and CA1508 union switch note; DROP the stale `.RequireAuthorization(policy => ...)` lambda caveat disproved by `RequireAuthorization_PolicyBuilderLambda_AddsAuthorizeData`).

3. **Prune unused repo agent definitions (0x invoked in 60 sessions):**
   - **Keep:** `.claude/agents/code-reviewer.md`, `.codex/agents/code-reviewer.toml`, `.claude/agents/scout.md`, `.codex/agents/scout.toml`, `.agents/agents/scout.md`, `.gemini/agents/scout.md`.
   - **Delete (18 files):** `api-designer`, `build-error-resolver`, `devops-engineer`, `dotnet-architect`, `ef-core-specialist`, `performance-analyst`, `refactor-cleaner`, `security-auditor`, `test-engineer` in BOTH `.claude/agents/*.md` and `.codex/agents/*.toml`.

4. **Consolidate & shrink `.claude/rules/` (target: `<= 1` `alwaysApply: true` file under `2.5 KB`, total `.claude/rules/` cut by >= 55% from `42,181 B`):**
   - **Delete** `priorities.md`, `git-workflow.md`, `hooks.md`, and `agents.md` (duplicating `AGENTS.md`, `pre_tool_guard.py`, and `workflow.md`).
   - **Consolidate** essential always-on workflow/tool rules into `.claude/rules/workflow.md` (`alwaysApply: true`, target `<= 2.2 KB`): `spannercg_explore` + `cwm-roslyn-navigator` (including C# 15 `get_diagnostics` caveat), `scout` / `code-reviewer` routing, model aliases, MTP `Test run summary` note, and format/restore hook etiquette.
   - **Shrink** the 7 `paths:`-scoped rules (`architecture.md`, `coding-style.md`, `error-handling.md`, `performance.md`, `security.md`, `testing.md`, `packages.md`):
     - Delete every claim now enforced by `.editorconfig`, Roslyn analyzers, `ArchitectureTests`, or `RepoGuardrailTests`, and delete generic textbook C# code blocks (especially MVC `ControllerBase` examples in `security.md`!).
     - Keep ONLY concise, high-signal, non-enforceable repo invariants and judgment calls (PostgreSQL `NpgsqlDataSource`/`xmin`/`DateTimeOffset` offset-0/trailing-space details, Data Protection key ring persistence, 404-not-403 cross-tenant isolation, global rate-limiter floor, no-PII logging, `user-secrets` policy, `security-vulnerability-review-catalog.md` pointer, `auth.invalid-credentials` anti-enumeration rule, p99 SLOs, split queries, `ICollectionFixture` sharing, ArchUnit positive-control rule, NU1903 `Microsoft.Bcl.Cryptography` pin reason, ADR cadence).
     - Ensure every relative file path still mentioned in `.claude/rules/*.md` exists on disk (verified by `RepoGuardrailTests`!).

5. **Clean `MEMORY.md`:**
   - Remove stale lines (the `00-Recreate-v2.md` tutorial note pointing to the deleted draft and the obsolete "CA1515 is off only for controllers" phrase — MVC controllers were removed in Phase 5). Keep all verified Windows/Codex/SDK-11/NU1903/CA1307-CA1865 build gotchas.

6. **Emit Audit Scorecard & Protected `AGENTS.md` Proposal:**
   - Write `docs/context-audit/proposed-AGENTS.md`: a cleaned, Phase-13-complete replacement for `AGENTS.md` (target `<= 12 KB`, down from `21.8 KB`) that drops prose now enforced by `ArchitectureTests` / `RepoGuardrailTests`, emphasizes executable invariants plus **Correctness > Security > Performance > Simplicity** (post-LLM priority: mechanical tests and analyzers enforce structure while security and measured performance stay front and center), and reflects the pruned skills (`verify`, `minimal-api`), agents (`scout`, `code-reviewer`), and rules (`workflow.md` + 7 scoped rules). Do NOT edit the real `AGENTS.md`.
   - Write `docs/context-audit/audit-report.md`:
     - Exact before/after byte table by bucket (`HOT_ROOT` current + proposed, `ALWAYS_ON` rules, `SCOPED` rules, `REPO_SKILL`, `REPO_AGENT`, `HANDOFF_STALE_CHECK`, `00-Recreate-v2.stage.md`).
     - Classification ledger showing what moved to executable code (naming every test in `RepoGuardrailTests`), what was deleted/archived based on 0x transcript usage, and what rare guardrails + cold docs were intentionally preserved.
     - Note on local git-ignored clutter (`.tmp-v3-*`, `artifacts/claude-review/`) that JP can delete manually if desired.

### Phase 2 Exit Criteria
- All verification gates pass (`dotnet format --verify-no-changes`, `dotnet build`, `scripts/check_openapi.py`, `test_pre_tool_guard.py`, `ArchitectureTests`, `RepoGuardrailTests`).
- `AGENTS.md` and all hook/governance files remain completely untouched (`git diff AGENTS.md` is empty).
- Total always-on `.claude/rules/` bytes dropped by >= 80%, total `.claude/rules/` bytes dropped by >= 55%, repo skills/agents shrunk as specified, and `docs/context-audit/audit-report.md` + `docs/context-audit/proposed-AGENTS.md` exist and are complete.

### Phase 2 Status (2026-12-31): implemented except one deletion, awaiting workflow gate and review

- Open: `.claude/rules/agents.md` could not be deleted, because the repo guard treats it as a protected policy file. JP runs `git rm .claude/rules/agents.md`. Until then the always-on cut is 60.9%, not 80%.
- Open: JP adopts `docs/context-audit/proposed-AGENTS.md`; live `AGENTS.md` still names deleted items.
- Measured: rules 42,181 B to 14,336 B; test project build 0 warnings; `RepoGuardrailTests` 74/74.
- Not run here: full build, format, OpenAPI check, `ArchitectureTests` (workflow gate) and `test_pre_tool_guard.py`.
- Details and ledger: `docs/context-audit/audit-report.md`.
- Attempt 2 fixed three review findings in the `verify` skill: the unmarked-route check is scoped to `PatientBooking.Api\` (measured 56 routes, 0 unmarked), the container check names all five required variables, and the diff review covers staged and untracked content. The proposal's route line carries the same scope.

---

## Settled Decision Before Phase 1 Resume (2026-12-31, JP Approved)

- **Keep `DeleteAccountHandler` and `DeleteUserHandler` untouched (Option 1 — best runtime/DI/build profile, zero Auth churn while Docker is paused):**
  - Do NOT split `DeleteAccountHandler` or `DeleteUserHandler` into 4 handlers.
  - Update `RepoGuardrailRules.HandlerAndServiceViolations` so that:
    - Every `*Handler` under `PatientBooking.Api.Application.Features.*` must still be `public sealed`.
    - Every `*Handler` EXCEPT the explicit 2-handler dual-verb set (`DeleteAccountHandler`, `DeleteUserHandler` matched by full type name) must expose a `public HandleAsync` method whose last parameter is `CancellationToken`.
    - Each handler in the explicit dual-verb set (`DeleteAccountHandler`, `DeleteUserHandler`) must expose at least one public `*Async` method (specifically `SoftDeleteAsync` / `HardDeleteAsync` or any public `*Async` entrypoint), and EVERY public `*Async` method on it must take `CancellationToken` last.
    - Add unit tests in `RepoGuardrailTests` proving: (a) a non-carved-out handler missing `HandleAsync` still fails; (b) a dual-verb handler with a public `*Async` method missing a trailing `CancellationToken` fails; (c) `HandlerAndServiceViolations_ApplicationFeatures_ReportsNothing` now passes 100% cleanly on the real `Application` assembly!
- **Keep existing Phase 1 working-tree work:** `RepoGuardrailTests.cs`, `RepoGuardrailRules.cs`, `CSharpCodeMasker.cs`, `ArchitectureTests.cs`, and the 13 newly `sealed` DTOs are already implemented and passing 68/69 tests — finish the dual-verb rule update cleanly so Phase 1 reaches 100% green, passes `dual-high` review, and commits.
- **Note for Phase 2 on `RequireAuthorization` lambda:** `RequireAuthorization_PolicyBuilderLambda_AddsAuthorizeData` proved that on .NET 11, `.RequireAuthorization(policy => ...)` DOES add `IAuthorizeData`. Drop that stale caveat from `.claude/rules/architecture.md` and `.claude/skills/minimal-api/SKILL.md` (and `.agents/skills/minimal-api/SKILL.md`).
- **Note on `AbsentPathAllowlist` in Phase 2:** Once Phase 2 deletes the stale `00-Recreate-v2.md` reference from `MEMORY.md`, remove `"00-Recreate-v2.md"` from `RepoGuardrailRules.AbsentPathAllowlist` too if it is no longer needed (keep `"credentials.json"` only if `security.md` still names it).
