# Source: dotnet-agent-kit, through IndustrialHinterlands.App

- Upstream: <https://github.com/codewithmukesh/dotnet-agent-kit> (formerly `dotnet-claude-kit`),
  tag `v0.15.0` (2026-12-01). MIT license, copied as `dotnet-agent-kit-LICENSE`.
- Nothing was fetched from the web. Files came from the local copy in
  `../IndustrialHinterlands.App` (imported there 2026-12-05 from v0.15.0; see its
  `.claude/dotnet-agent-kit-SOURCE.md`).
- Refreshed into PatientBooking.App on 2026-12-18 (modernization Phase 1). This replaces the
  2026-07-25 `dotnet-claude-kit` import (commit `cd83d31`), whose 48 generic skill copies under
  `.agents/skills/` were shadowing newer user-level skills.

## What came from where

| Item | Source | Adaptation |
|---|---|---|
| `AGENTS.md` | Previous `CLAUDE.md` + IndustrialHinterlands structure | Canonical; every operational rule kept (manual `--migrate`, RabbitMQ outbox, Dokploy runbook, PII protection, solo scope, Roslyn-first). `CLAUDE.md`/`GEMINI.md` became import pointers |
| `rules/workflow.md` | IndustrialHinterlands | Verbatim |
| `rules/coding-style.md` | IndustrialHinterlands + previous PatientBooking comment rules | Analyzer table matched to this repo's `.editorconfig` |
| `rules/testing.md`, `packages.md` | IndustrialHinterlands | Rewritten for SQL Server/RabbitMQ/smtp4dev Testcontainers and root-level central package management |
| `rules/architecture.md` | Previous PatientBooking | Controllers-vs-Minimal-API conflict removed: `IEndpoint` Minimal APIs since Phase 5 |
| `rules/security.md`, `error-handling.md` | Previous PatientBooking | Repo specifics added (user-secrets, Data Protection key ring, Result codes) |
| `rules/agents.md`, `git-workflow.md`, `hooks.md`, `performance.md`, `priorities.md` | Previous PatientBooking | Kept; hook paths fixed |
| `docs/knowledge/dotnet-whats-new.md` | New | Full .NET 11 / C# 15 / ASP.NET Core 11 / EF Core 11 coverage, checked against Microsoft Learn "What's new" pages on 2026-12-18 (moved from `.claude/knowledge/` to provider-neutral `docs/knowledge/` in Phase 2) |
| `agents/scout` (+ `.agents/`, `.gemini/`, `.codex/` copies) | IndustrialHinterlands | Project name |
| Other `agents/*` and `.codex/agents/*.toml` | Previous PatientBooking | Codex pointers now read `AGENTS.md` and `.agents/skills/` |
| `skills/checkpoint`, `verify`, `wrap-up`, `workflow-mastery` | IndustrialHinterlands | Examples, paths, solution name, and change-type extras rewritten for this repo |
| `skills/dream-pass`, `audit-usage` | IndustrialHinterlands | Verbatim |
| `skills/minimal-api`, `ef-core`, `aspnet-auth`, `aspnet-testing` | New, on IndustrialHinterlands' outline | Written for MVC→Minimal API, SQL Server, JWT + Identity + Google, Testcontainers |
| `skills/tutorial-author` | Previous PatientBooking | Kept |
| `.claude/hooks/*`, `.claude/settings.json` | IndustrialHinterlands (v0.15.0 hook set) | `pre-build-validate.sh` kept from PatientBooking (root-level props only); `enabledPlugins` kept |
| `.codex/config.toml`, `.codex/hooks/*`, `.agents/hooks*`, `.gemini/settings.json` | IndustrialHinterlands | Solution name |

## Fixes carried in with the v0.15.0 hooks

- `post-edit-format` (`.codex` `.ps1`/`.sh`, `.agents` `.ps1`, `.claude` `.sh`) runs
  `dotnet format` from the project folder with a relative `--include`; an absolute path matched
  nothing and exited 0.
- `pre-commit-antipattern.sh` no longer suggests `git commit --no-verify`.
- `stop-format.sh` formats queued `.cs` files once per turn instead of per edit.

## How the pieces are wired

- **Instructions:** `AGENTS.md` canonical; `CLAUDE.md` (`@AGENTS.md`) and `GEMINI.md`
  (`@./AGENTS.md`) import it; Codex reads it natively (`.codex/config.toml`).
- **Skills:** `.claude/skills/` and `.agents/skills/` are byte-identical. Edit one, copy it over
  the other. Generic skills stay user-level (`~/.claude/skills`, `~/.agents/skills`) and in the
  `dotnet-web-api@jp-local` plugin.
- **Hooks:** `.claude/settings.json` (Claude Code), `.codex/hooks.json` (Codex),
  `.agents/hooks.json` (Antigravity). Git pre-commit hooks are installed per clone.
- **Roslyn MCP:** global tool `cwm.roslynnavigator` 0.15.0.

To refresh from a newer kit release, diff the upstream files named above against the pinned
tag, re-apply the adaptations, and update this file.
