---
alwaysApply: true
description: >
  Workflow: Roslyn MCP before file reads, subagent and model routing across
  clients, proof before done, hook behavior, and conventional atomic commits.
---

# Workflow

## Navigation and subagents

- Query code intelligence before opening source files:
  - Use `spannercg_explore` first for cross-file flows, architecture surveys, and blast-radius questions (1 call returns line-numbered source, call paths, and dependents).
  - Use `cwm-roslyn-navigator` for live compiler-exact C# checks: `find_symbol`, `find_references`, `get_symbol_source`, `get_file_outline`, `get_di_registrations`, `get_endpoint_map` (before adding or reviewing a route), and `get_project_graph` (before adding a project or reference). If answers come back empty, check `get_workspace_status`. Navigator 0.15.0 cannot parse C# 15 `union`/`closed` (the `Outcome`/`AppError` types), so its `get_diagnostics` reports false CS errors and finds no symbol for them; use `dotnet build` as the diagnostics authority.
  - Treat line-numbered code returned by `spannercg_explore` or `get_symbol_source` as already read. Do not re-open those files or re-verify graph results with grep unless flagged stale or you need lines outside the returned slice.
- When the MCP server is unavailable, hand read-only lookups to the fast subagent: `scout` on Haiku (Claude Code), `scout` (Codex), `scout` or `research` on `flash` or `flash_lite` (Antigravity), `scout` (Gemini CLI).
- Route specialist work: `build-error-resolver` for a red build, `code-reviewer` for reviews, `refactor-cleaner` for cleanup, `security-auditor` for auth, input, secrets, and hosting, `ef-core-specialist` for schema, queries, and migrations. One focused task per subagent. Do one-liners inline.
- Name models by alias (`haiku`, `sonnet`, `opus`, `fable`), never by pinned ID.
- Load the matching skill when its topic starts: repo skills in `.claude/skills/` (mirrored in `.agents/skills/`), generic C# skills in `~/.claude/skills/`.

## Proof and hooks

- Done needs proof: the "Done means" commands in `AGENTS.md` pass, or `/verify` reports READY FOR REVIEW. Read the MTP `Test run summary` block (`total`, `failed`, `succeeded`) as the test evidence; `post-test-analyze.sh` does not parse MTP output.
- Keep what the formatter writes. Claude Code queues edited `.cs` files in `post-edit-format.sh`, and `stop-format.sh` formats them once when the turn ends. After a `.csproj` edit, `post-scaffold-restore.sh` runs `dotnet restore`; build once it finishes.
- Commits run with their hooks (`--no-verify` is off the table) and `master` is never force-pushed. A failing hook names a cause to fix.

## Commits

- Conventional prefix (`feat:`, `fix:`, `refactor:`, `test:`, `docs:`, `chore:`) and a body that says why. Work directly on `master`; no feature branches.
- One logical change per commit, with its tests in the same commit.
