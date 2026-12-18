---
name: audit-usage
description: Read-only audit of what loads at session start in Claude Code, Antigravity, Codex, and Gemini CLI, with token estimates.
disable-model-invocation: true
---

# Audit usage

A read-only cost and configuration report for the four clients used in this repository. Edit
nothing unless JP asks.

## Steps

1. **Inventory startup context.** Measure LF-normalized UTF-8 bytes and lines. Estimate tokens
   as `ceil(bytes / 4)` and label estimates `inferred` from `measured` bytes.
   - **Shared:** `AGENTS.md`, `MEMORY.md`.
   - **Claude Code:** `CLAUDE.md` (imports `AGENTS.md`), `.claude/rules/*.md`, the frontmatter
     of each `.claude/skills/*/SKILL.md` (split model-invoked from
     `disable-model-invocation: true`, which loads nothing), `.claude/settings.json`,
     `.claude/settings.local.json`, and configured MCP servers if readable.
   - **Antigravity:** the `AGENTS.md` chain, `.agents/skills/*/SKILL.md` frontmatter,
     `.agents/agents/*.md`, `.agents/hooks.json`. Note headroom against its 24 KB per-file rule
     cap and 20,000-token aggregate rules budget.
   - **Codex:** `AGENTS.md` (native), `.codex/config.toml`, `.codex/agents/*.toml`,
     `.agents/skills/*/SKILL.md` frontmatter, `.codex/hooks.json`.
   - **Gemini CLI:** `GEMINI.md` (imports `AGENTS.md`), `.gemini/agents/*.md`, and
     `.gemini/settings.json` if present.
2. **Agent roster.** From `.claude/agents/*.md`, `.codex/agents/*.toml`, `.agents/agents/*.md`,
   `.gemini/agents/*.md`, and the routing in `AGENTS.md`: each agent, client, model or tier,
   and tool scope.
3. **Prompt-cache breakers** (label each `measured` or `inferred`): dates, counters, or other
   changing text in always-loaded files or hooks that inject context; often-edited files near
   the top of the prompt; the same skill loaded from both the repo and `~/.claude/skills`;
   large MCP tool schemas loaded into read-only agents.
4. **Report.**
   - Table 1, sorted by estimated tokens descending: `Item | Clients | Bytes | Est. tokens | Basis`.
   - Table 2: `Agent | Client | Model or tier | Read-only?`.
   - Cache-breaker findings and the top 3 concrete trims.
