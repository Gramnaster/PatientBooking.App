---
alwaysApply: true
description: >
  Enforces MCP-first tool usage, subagent routing for parallel work,
  and agent selection guidance for .NET projects.
---

# Agent & Tool Usage Rules

## MCP Tools Before File Reading

- **DO** use `spannercg_explore` first for cross-file flows, architecture surveys, and blast-radius analysis.
  Rationale: One call returns verbatim line-numbered source, call paths, and dependents instead of multi-turn search/read loops.

- **DO** use Roslyn MCP tools (`find_symbol`, `find_references`, `get_symbol_source`, `get_endpoint_map`, `get_di_registrations`, `get_type_hierarchy`) for live compiler-exact C# lookups and uncommitted edits.
  Rationale: Roslyn reflects live compiler bindings and ASP.NET Core wiring without waiting for an index sync.

- **DO** use `get_project_graph` before making any structural changes (new projects, moved references).
  Rationale: Understanding the dependency tree prevents circular references and misplaced code.

- **DO** use `get_diagnostics` after modifications instead of running `dotnet build` when possible, except for C# 15 `union`/`closed` code, which navigator 0.15.0 cannot parse (see `workflow.md`).
  Rationale: Roslyn diagnostics are faster and return structured data without build artifacts.

- **DON'T** read entire files to find a single method or type, and **DON'T** re-open files or re-verify with grep after `spannercg_explore` or `get_symbol_source` already returned their verbatim lines (unless flagged stale or editing outside those lines).
  Rationale: Re-reading already-returned code doubles cached input tokens across the rest of the session.

## Subagent Routing

- **DO** use subagents for parallel research, exploration, and independent tasks.
  Rationale: Subagents keep the main context window clean and enable concurrent work.

- **DO** assign one task per subagent for focused execution.
  Rationale: Mixed-task subagents produce unfocused results and harder-to-review outputs.

- **DO** route to specialist agents for domain-specific work. Check AGENTS.md for the routing table.
  Rationale: Specialist agents carry pre-loaded skills and domain context that generalists lack.

- **DON'T** use subagents for trivial, single-step tasks. The overhead is not worth it.
  Rationale: Spawning a subagent for a one-liner adds latency without benefit.

## Model Selection

- **DO** use Sonnet for routine tasks: formatting, simple refactors, test generation, boilerplate.
  Rationale: Sonnet is faster and cheaper for well-defined, low-ambiguity work.

- **DO** use Opus for complex architecture decisions, design reviews, and multi-system analysis.
  Rationale: Opus handles nuance, trade-offs, and large context better for high-stakes decisions.

- **DO** escalate to Fable for the highest-stakes work: greenfield architecture for long-lived systems, or problems that resisted an Opus pass.
  Rationale: Fable is the frontier tier above Opus. Reserve it for decisions where a mistake is very expensive.

- **DO** use model aliases (`fable`, `opus`, `sonnet`, `haiku`) in agent frontmatter and configs — never pinned version IDs.
  Rationale: Aliases track the latest version of each tier; pinned IDs rot when new versions ship.

## Skill Loading

- **DO** load relevant skills before starting work. Check AGENTS.md skill maps for the current task domain.
  Rationale: Skills carry opinionated patterns and anti-patterns that prevent common mistakes.

- **DON'T** start implementation without checking if a relevant skill exists.
  Rationale: Re-discovering best practices wastes time when they are already codified.

## Quick Reference

| Need | Tool / Approach |
|---|---|
| Find where a type is defined | `find_symbol` |
| Understand who calls a method | `find_callers` |
| Check public API surface | `get_public_api` |
| Verify no regressions | `get_diagnostics` |
| Parallel research | Subagent |
| Architecture decision | Opus + specialist agent |
| Routine refactor | Sonnet |
