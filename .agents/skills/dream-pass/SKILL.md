---
name: dream-pass
description: Audit MEMORY.md against recent sessions and the repository, and keep it a verified index under 200 lines.
disable-model-invocation: true
---

# Dream pass

Keep `MEMORY.md` a short, verified index shared by Claude Code, Codex, Antigravity, and Gemini
CLI sessions.

## Steps

1. **Read memory.** `MEMORY.md`, plus `.claude/handoff.md` and `.claude/instincts.md` if they
   exist.
2. **Gather the last 10 sessions** for the client you are running in:
   - Claude Code: the 10 newest `*.jsonl` under `~/.claude/projects/<project-slug>/`.
   - Codex: the 10 newest logs under `~/.codex/sessions/` for this workspace.
   - Antigravity: `~/.gemini/antigravity/brain/*/.system_generated/logs/transcript.jsonl` for
     this workspace.
   - Gemini CLI: its chat logs under `~/.gemini/tmp/` for this workspace, if that folder
     exists.
   If the logs sit outside your read access, say so (`measured`) and fall back to
   `git log -n 20` and `.claude/handoff.md`.
3. **Verify every entry** against the repository, its config, and git history. Change or
   remove an entry only with proof (`file:line` or a commit hash), labeled `measured` or
   `inferred`. Add durable corrections from the sessions that memory lacks.
4. **Compact.** Merge duplicates. Keep the file under 200 lines. If detail pushes it past 150,
   move the detail to `.claude/knowledge/` or `docs/` and leave a one-line pointer. Use
   American spelling and no em dashes.
5. **Show the diff and wait.** Present a unified diff of every proposed change and a table of
   what was fixed, merged, or pruned with its proof. Write nothing until JP says yes.
