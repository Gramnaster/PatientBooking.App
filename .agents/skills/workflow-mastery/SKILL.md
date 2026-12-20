---
name: workflow-mastery
description: Reference for working efficiently on this .NET repo with coding agents (worktrees, planning, hooks, permissions, subagents, context budget).
disable-model-invocation: true
---

# Workflow mastery for this repository

Strategy on top of `AGENTS.md` and `.claude/rules/workflow.md`, which hold the rules. This file
is the how and the why.

## Principles

1. **Parallel over sequential.** Separate git worktrees let several sessions work without
   touching each other's files.
2. **Plan, then execute.** A plan with 3 to 6 checkable success criteria turns a multi-file
   change into one clean pass.
3. **Verification closes the loop.** Build, test, `get_diagnostics`, and
   `dotnet format --verify-no-changes`, or the `verify` skill, before anything is called done.
4. **Context is a budget.** A source file costs 500 to 2,000 tokens to read, a Roslyn MCP
   query 30 to 150.
5. **Automate the repeated.** Anything done daily becomes a hook, a skill, or a subagent.
6. **Compound knowledge.** A correction becomes a `MEMORY.md` entry (the global
   `instinct-system` skill), and `/dream-pass` keeps that file honest.

## Parallel sessions with worktrees

```sh
git worktree add ../PatientBooking.App-bookings -b feature/booking-reschedule master
git worktree add ../PatientBooking.App-auth -b feature/identity master
```

| Worktree | Task |
|---|---|
| `-bookings` | A feature slice: service, endpoints, tests |
| `-auth` | Identity and sessions |
| main checkout | Reviews and read-only investigation |

Each worktree builds its own `bin/` and `obj/`. Only one can run the smoke run on port 5183 at a
time, and each running `PatientBooking.Api.exe` locks its own worktree's output. Remove
a finished worktree with `git worktree remove <path>` after its branch merges.

## Hooks already wired

- **Claude Code** (`.claude/settings.json`): `pre-bash-guard.sh` blocks destructive git and
  `rm -rf`, `post-edit-format.sh` queues edited `.cs` files, `stop-format.sh` formats them once
  per turn, and `post-scaffold-restore.sh` restores after a `.csproj` edit.
- **Codex** (`.codex/hooks.json`): the same guard, per-edit formatting, and restore, with
  PowerShell variants under `commandWindows`. Trust a changed hook's hash in `/hooks` first.
- **Antigravity** (`.agents/hooks.json`): command guard and per-edit formatting.

Set `CWM_POST_EDIT_FORMAT=edit` to format after every edit in Claude Code, or `off` to stop.
Details in `.claude/hooks/README.md`.

## Permissions

Machine-local grants go in `.claude/settings.local.json`, which `.gitignore` excludes. A
starting set for this repo:

```json
{
  "permissions": {
    "allow": [
      "Bash(dotnet build *)",
      "Bash(dotnet test *)",
      "Bash(dotnet format *)",
      "Bash(dotnet restore *)",
      "Bash(dotnet list *)",
      "Bash(git status *)",
      "Bash(git diff *)",
      "Bash(git log *)",
      "mcp__cwm-roslyn-navigator__find_symbol",
      "mcp__cwm-roslyn-navigator__get_diagnostics",
      "mcp__cwm-roslyn-navigator__get_endpoint_map"
    ]
  }
}
```

Leave `git push`, `docker compose`, and anything touching the VPS or Dokploy off the list:
`AGENTS.md` requires showing those commands and waiting for approval.

## Planning

For a change touching three or more files or any architecture choice:

1. Read the matching sources: `AGENTS.md` (Architecture) for placement, the
   modernization handoff and its phase file for scope, `docs/knowledge/` and `docs/decisions/` for prior lessons.
2. Write the plan with 3 to 6 checkable success criteria ("`GET /api/Booking/{id}` returns
   404 for another patient's booking, covered by a test").
3. Ask a second session to attack the plan as a staff engineer before implementing.
4. When implementation drifts from the plan, stop and re-plan instead of pushing through.

## Prompts that raise quality

```
Review these changes as a staff .NET engineer. Check: unmarked endpoints in get_endpoint_map,
missing membership checks, dropped CancellationToken, tracked read-only queries, exceptions
used for expected failures, personal data in logs.
```

```
Prove it works: run the tests and show the output, then the smoke run from the `verify` skill.
```

```
Knowing everything you know now, scrap this and write the simplest version that meets the
success criteria.
```

## Subagents

The roster lives in `.claude/agents/` (Codex pointers in `.codex/agents/`): `scout`,
`build-error-resolver`, `code-reviewer`, `refactor-cleaner`, `security-auditor`,
`ef-core-specialist`.

Offload to a subagent when exploring more than three unfamiliar files, when output is verbose
(test runs, diagnostics), or when the journey is long and the answer short. Stay in the main
context when editing a file already read or for one or two MCP queries. Ask for compressed
answers: "List every caller of `BookingServices.CreateBookingAsync` as `path:line`, one line each, under
2 KB."

## Context budget

| Need | Cheapest source |
|---|---|
| Where a type lives | `find_symbol` |
| Its API | `get_public_api`, `get_file_outline` |
| Who calls it | `find_references`, `find_callers` |
| Route inventory and auth posture | `get_endpoint_map` |
| Project references | `get_project_graph` |
| Exact text to edit | Read the file, in full |

Read in full only the files you will edit. Warning signs: ten or more files read, rereading
files already seen, forgetting earlier decisions. Recovery: summarize what you know in 5 to 10
lines, move further exploration to subagents and MCP queries, and suggest a fresh session if
the context stays heavy. Load a skill when its topic arrives, not in advance.

## Decision guide

| Situation | Move |
|---|---|
| Three or more files, or an architecture choice | Plan first, with success criteria |
| A one-line fix | Fix, then build and test the affected project |
| Build, tests, and review all needed | Separate worktrees or subagents |
| Need a type's shape or location | Roslyn MCP, not a file read |
| Exploring unfamiliar code | `scout` |
| Three failed attempts at one problem | Stop and report to JP |
| A correction from JP | `MEMORY.md` through `instinct-system` |
