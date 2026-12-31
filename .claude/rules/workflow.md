---
alwaysApply: true
description: >
  Code navigation, subagent routing, proof before done, and commits.
---

# Workflow

Priority: **Correctness > Security > Performance > Simplicity**.

## Navigation and subagents

- Start with `spannercg_explore` for cross-file flows, architecture surveys and blast radius.
- Use `cwm-roslyn-navigator` for compiler-exact checks (symbols, references, endpoints, DI,
  project graph). Version 0.15.0 cannot parse C# 15 `union`/`closed`, so its `get_diagnostics`
  reports false errors around `Outcome`/`AppError`; `dotnet build` is the authority.
- Do not re-read or grep-verify source those tools returned, unless it is flagged stale or you
  need other lines.
- Route lookups to `scout` and reviews to `code-reviewer`, one task each.
- Name models by alias (`haiku`, `sonnet`, `opus`, `fable`), never by pinned ID.

## Proof and hooks

- Done means the commands in `AGENTS.md` (Done means) pass, or `/verify` reports READY FOR
  REVIEW. Read the MTP `Test run summary` (`total`, `failed`, `succeeded`);
  `post-test-analyze.sh` does not parse it.
- Keep the formatter's output. After a `.csproj` edit, let the restore hook finish before building.

## Commits

- Work on `master`; no feature branches.
- Atomic conventional commits (`feat:`, `fix:`, `refactor:`, `test:`, `docs:`, `chore:`), tests
  included, with a body that says why.
- Never `--no-verify` or force-push. Fix what a failing hook reports.
