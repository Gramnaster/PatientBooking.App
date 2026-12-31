# Context audit report (2026-12-31)

## Open items

- `.claude/rules/agents.md` (3,985 B, `alwaysApply: true`) is still there. The repo guard rejected
  its deletion as a protected policy file, and no workaround was tried. So the always-on cut is
  60.9%, short of the 80% target. JP can finish it with `git rm .claude/rules/agents.md`, then
  update its row in `.claude/dotnet-agent-kit-SOURCE.md`.
- Live `AGENTS.md` still names deleted rules, agents and skills, because it is protected. To adopt
  the replacement, JP reviews it and runs, from the repo root:
  `Copy-Item docs/context-audit/proposed-AGENTS.md AGENTS.md`. The proposal assumes
  `agents.md` is removed too.

## Bytes

Measured with `wc -c` on the working tree. "Before" is the baseline in
`docs/context-audit-handoff.md`.

| Bucket | Before | After | Change |
|---|---:|---:|---:|
| `HOT_ROOT`, current `AGENTS.md` | 24,462 | 24,191 | -1.1% |
| `HOT_ROOT`, with the proposal | 24,462 | 14,390 | -41.2% |
| `ALWAYS_ON` rules | 13,885 | 5,430 | -60.9% |
| `ALWAYS_ON` rules, once `agents.md` is gone | 13,885 | 1,445 | -89.6% |
| `SCOPED` rules (7 files) | 28,296 | 8,906 | -68.5% |
| All of `.claude/rules/` | 42,181 | 14,336 | -66.0% |
| All of `.claude/rules/`, once `agents.md` is gone | 42,181 | 10,351 | -75.5% |
| `REPO_SKILL` (both roots) | 189,854 | 13,624 | -92.8% |
| `REPO_AGENT` | 47,289 | 10,910 | -76.9% |
| `HANDOFF_STALE_CHECK` | 13,614 | 0 | -100% |
| `00-Recreate-v2.stage.md` | 194,028 | 0 | -100% |

Of the skill bytes, 50,539 were moved to `docs/archive/tutorial-author/`, not removed.
`proposed-AGENTS.md` is 11,995 B against `AGENTS.md` at 21,796 B.

## Ledger

### Prose now enforced by code

| Rule | Test in `RepoGuardrailTests` |
|---|---|
| Every route: explicit auth, name, summary, tags, `/api/` literal, unique name | `MapApi_EveryEndpoint_MeetsTheContract`, `EndpointViolations_EachBrokenEndpoint_ReportsExactlyThatRule` |
| Policy-builder lambda does add `IAuthorizeData` (stale caveat removed) | `RequireAuthorization_PolicyBuilderLambda_AddsAuthorizeData` |
| Banned packages, central versions and build properties | `PackagesAndProjects_SolutionFiles_FollowCentralGovernance`, `ProjectFileViolations_BrokenProject_IsReported`, `ProjectFileViolations_CleanProject_ReportsNothing` |
| `TimeProvider`, `IHttpClientFactory`, no retry strategy, `ILike`, any-origin CORS, or legacy caches in Application | `SourceViolations_ProductionSources_ReportsNothing`, `SourceViolations_ViolatingSnippet_IsReportedWithItsLine`, `SourceViolations_TokensInCommentsAndLiterals_ReportsNothing`, `SourceViolations_CacheOutsideApplication_ReportsNothing`, `Mask_AnySource_PreservesLengthAndNewlines`, `Mask_CodeAroundLiterals_IsKept` |
| Sealed handlers with `HandleAsync(..., CancellationToken)`, no `*Service`, sealed DTOs | `HandlerAndServiceViolations_ApplicationFeatures_ReportsNothing`, `UnsealedContractViolations_FeatureNamespaces_ReportsNothing`, `HandlerAndServiceViolations_BrokenType_IsReported`, `HandlerAndServiceViolations_DualVerbHandlers_ReportNothing`, `HandlerAndServiceViolations_BrokenDualVerbHandler_IsReported`, `HandlerAndServiceViolations_DualVerbShapeNotCarvedOut_NeedsHandleAsync`, `SliceRules_CompliantTypes_ReportNothing`, `UnsealedContractViolations_UnsealedDto_IsReported` |
| Identical skill mirrors | `MirrorViolations_RepoSkillDirectories_AreIdentical`, `MirrorViolations_DifferingDirectories_IsReported` |
| Paths cited in rules and `MEMORY.md` exist | `PathViolations_RulesAndMemory_ReferenceExistingPaths`, `ExtractPathReferences_MixedMarkdown_KeepsOnlyRepoPaths`, `PathViolations_ResolvableAndMissingPaths_ReportsOnlyTheMissingOne` |

`ArchitectureTests` already covered layering, endpoint placement, no controllers and raw SQL
quoting. The `IMemoryCache`/`IDistributedCache` scan covers only the Application project, so
`performance.md` still says to cache with `HybridCache`.

### Deleted or archived

Telemetry covers the last 60 sessions and counts only Skill tool calls and `subagent_type`
calls. It does not show files read directly, or use by Codex or Antigravity outside those calls.

- Skills deleted (0x): `audit-usage`, `checkpoint`, `dream-pass`, `wrap-up`, `workflow-mastery`,
  `aspnet-testing`, `aspnet-auth`, `ef-core`.
- Skill archived (0x): `tutorial-author`, to `docs/archive/tutorial-author/`.
- Agents deleted (0x), `.claude` and `.codex` copies: `api-designer`, `build-error-resolver`,
  `devops-engineer`, `dotnet-architect`, `ef-core-specialist`, `performance-analyst`,
  `refactor-cleaner`, `security-auditor`, `test-engineer`. `scout` was also 0x and is kept by
  design.
- Stale files: `.claude/handoff.md`, `.codex/handoff.md`, `00-Recreate-v2.stage.md`.
- Rules deleted as duplicates: `priorities.md`, `git-workflow.md`, `hooks.md`. Their live content
  is in `workflow.md`.

### Salvaged from `ef-core` and `aspnet-auth`

| Fact | Now in |
|---|---|
| Pinned Data Protection purpose, persistent key ring | `security.md` |
| Refresh-token reuse revocation, table-derived roles, 2FA pending-token audience | `security.md` |
| Migration-only GiST exclusion, `23P01` replay check, constraints over app checks | `architecture.md` |
| Both DbSet declarations, migration review, no `database update --add` | `architecture.md` |
| `ExecuteUpdate` skips tracking, outbox in the same transaction, explicit `Select` | `architecture.md` |

### Preserved

Key-ring persistence, pinned protector purpose, 404-not-403, the global rate-limiter floor,
no-PII logging, `user-secrets`, the security catalog pointer and the `auth.invalid-credentials`
and `auth.invalid-refresh-token` codes are in the scoped rules. Manual `--migrate` stays in
`AGENTS.md` and the proposal. Nothing under `docs/` was deleted.

## Local clutter for JP

These are git-ignored and untouched: `.tmp-v3-final-corrections-20260905`,
`.tmp-v3-plan-revision-20260905` and `artifacts/claude-review/`. Empty
`.claude/agent-memory/dotnet-architect` and `.claude/agent-memory/test-engineer` folders also
remain.
