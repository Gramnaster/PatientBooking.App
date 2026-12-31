# Context audit report (2026-12-31)

## Status

All Phase 1, Phase 2, and human-approved governance closeout steps are complete (2026-12-31):
- Removed `.claude/rules/agents.md` (`3,985 B`, `alwaysApply: true`) and updated `.claude/dotnet-agent-kit-SOURCE.md`.
- Adopted `docs/context-audit/proposed-AGENTS.md` into `AGENTS.md` (incorporating `P2-05` and `F2` wording fixes).
- Removed git-ignored local clutter (`.tmp-v3-final-corrections-20260905`, `.tmp-v3-plan-revision-20260905`, `artifacts/claude-review/`, and empty `.claude/agent-memory/dotnet-architect` and `test-engineer` directories).

## Bytes

Measured on disk after governance closeout. "Before" is the baseline in
`docs/context-audit-handoff.md`.

| Bucket | Before | After | Change |
|---|---:|---:|---:|
| `HOT_ROOT` (`AGENTS.md`, `MEMORY.md`, pointers) | 24,462 | 14,449 | -40.9% |
| `ALWAYS_ON` rules (`workflow.md`) | 13,885 | 1,445 | -89.6% |
| `SCOPED` rules (7 files) | 28,296 | 9,008 | -68.2% |
| All of `.claude/rules/` | 42,181 | 10,453 | -75.2% |
| `REPO_SKILL` (both roots) | 189,854 | 13,624 | -92.8% |
| `REPO_AGENT` | 47,289 | 10,910 | -76.9% |
| `HANDOFF_STALE_CHECK` | 13,614 | 0 | -100% |
| `00-Recreate-v2.stage.md` | 194,028 | 0 | -100% |

Of the skill bytes, 50,539 were archived to `docs/archive/tutorial-author/`, not removed.
`AGENTS.md` is now 12,054 B against 21,796 B before (-44.7%).

## Ledger

### Prose now enforced by code

| Rule | Test in `RepoGuardrailTests` |
|---|---|
| Every route: explicit auth, name, summary, tags, `/api/` route prefix, unique name | `MapApi_EveryEndpoint_MeetsTheContract`, `EndpointViolations_EachBrokenEndpoint_ReportsExactlyThatRule` |
| Policy-builder lambda does add `IAuthorizeData` (stale caveat removed) | `RequireAuthorization_PolicyBuilderLambda_AddsAuthorizeData` |
| Banned packages, central versions and build properties | `PackagesAndProjects_SolutionFiles_FollowCentralGovernance`, `ProjectFileViolations_BrokenProject_IsReported`, `ProjectFileViolations_CleanProject_ReportsNothing` |
| `TimeProvider`, `IHttpClientFactory`, no retry strategy, `ILike`, any-origin CORS, or legacy caches in Application | `SourceViolations_ProductionSources_ReportsNothing`, `SourceViolations_ViolatingSnippet_IsReportedWithItsLine`, `SourceViolations_TokensInCommentsAndLiterals_ReportsNothing`, `SourceViolations_CacheOutsideApplication_ReportsNothing`, `Mask_AnySource_PreservesLengthAndNewlines`, `Mask_CodeAroundLiterals_IsKept` |
| Sealed handlers with `HandleAsync(..., CancellationToken)` (except dual-verb `DeleteAccountHandler`/`DeleteUserHandler`), no `*Service`, sealed DTOs | `HandlerAndServiceViolations_ApplicationFeatures_ReportsNothing`, `UnsealedContractViolations_FeatureNamespaces_ReportsNothing`, `HandlerAndServiceViolations_BrokenType_IsReported`, `HandlerAndServiceViolations_DualVerbHandlers_ReportNothing`, `HandlerAndServiceViolations_BrokenDualVerbHandler_IsReported`, `HandlerAndServiceViolations_DualVerbShapeNotCarvedOut_NeedsHandleAsync`, `SliceRules_CompliantTypes_ReportNothing`, `UnsealedContractViolations_UnsealedDto_IsReported` |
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
- Rules deleted as duplicates: `agents.md`, `priorities.md`, `git-workflow.md`, `hooks.md`. Their live content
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

## Local clutter cleanup

Removed git-ignored `.tmp-v3-final-corrections-20260905`, `.tmp-v3-plan-revision-20260905`,
`artifacts/claude-review/`, and empty `.claude/agent-memory/dotnet-architect` and
`.claude/agent-memory/test-engineer` folders.
