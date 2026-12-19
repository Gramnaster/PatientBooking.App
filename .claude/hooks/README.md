# Hooks

This directory holds three kinds of scripts. Only the first kind runs
automatically through Claude Code, registered in `.claude/settings.json`.
`hooks.json` is the same set in plugin form (`${CLAUDE_PLUGIN_ROOT}`), kept
for parity with the upstream kit.

## Claude Code hooks

These receive the hook payload as JSON on stdin:

| Script | Event | Purpose |
|---|---|---|
| `pre-bash-guard.sh` | PreToolUse (Bash) | Blocks force pushes, `git reset --hard`, `git clean -f`, `git checkout .`, and `rm -rf` outside `bin`, `obj`, `TestResults`, `.vs`, `node_modules`, or `/tmp` |
| `post-edit-format.sh` | PostToolUse (Edit\|Write) | Queues edited `.cs` files for end-of-turn formatting (`CWM_POST_EDIT_FORMAT=edit` formats per edit, `off` disables) |
| `stop-format.sh` | Stop | Formats the queued `.cs` files once per turn, one `dotnet format` call per project, through `format-lib.sh` |
| `post-scaffold-restore.sh` | PostToolUse (Edit\|Write) | Runs `dotnet restore` after a `.csproj` edit |
| `statusline.sh` / `statusline.ps1` | statusLine | Model, context use, and plan or cost |

## Git pre-commit hooks (install by hand, once per clone)

| Script | Purpose |
|---|---|
| `pre-commit-format.sh` | Fails the commit if `dotnet format whitespace --verify-no-changes` finds drift in staged `.cs` files |
| `pre-commit-antipattern.sh` | Fails the commit on `DateTime.Now`/`UtcNow`, `new HttpClient()`, or `async void` in staged `.cs` files |

```bash
# .git/hooks/pre-commit
#!/usr/bin/env bash
bash .claude/hooks/pre-commit-format.sh && bash .claude/hooks/pre-commit-antipattern.sh
```

A failing hook means a fix to make. Commits keep their hooks, and `master`
is never force-pushed.

## Utility scripts

| Script | Usage |
|---|---|
| `pre-build-validate.sh` | `bash .claude/hooks/pre-build-validate.sh .` checks for the `.slnx`, `Directory.Build.props`, `global.json`, `.editorconfig`, a test project, and one target framework |
| `post-test-analyze.sh` | `dotnet test PatientBooking.App.slnx 2>&1 \| bash .claude/hooks/post-test-analyze.sh` summarizes results. It does not parse MTP output yet (it reports "All 0 test(s) passed"), so read the MTP `Test run summary` directly |
