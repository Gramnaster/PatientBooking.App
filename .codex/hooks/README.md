# Codex hooks

`.codex/hooks.json` registers these. Each entry resolves the Git root at run
time. On native Windows, Codex runs `commandWindows` (the PowerShell
variants), because the plain `bash` command resolves to WSL and fails there.
After editing `hooks.json` or a script, open `/hooks` in a fresh Codex session
and trust the new hash before testing.

## Lifecycle hooks

| Script | Event | Purpose |
|---|---|---|
| `pre-bash-guard.ps1` / `.sh` | PreToolUse (Bash) | Denies force pushes, `git reset --hard`, `git clean -f`, `git checkout .`, and `rm -rf` outside build-artifact folders or `/tmp` |
| `post-edit-format.ps1` / `.sh` | PostToolUse (Edit\|Write) | Runs `dotnet format` on each edited `.cs` file, from the project's folder with a relative `--include` |
| `post-scaffold-restore.ps1` / `.sh` | PostToolUse (Edit\|Write) | Runs `dotnet restore` after a `.csproj` edit |

`hooks.json` in this folder is the plugin-form copy (`${CLAUDE_PLUGIN_ROOT}`)
kept for parity with the upstream kit. Codex reads `.codex/hooks.json`.

## Git pre-commit hooks (install by hand, once per clone)

| Script | Purpose |
|---|---|
| `pre-commit-format.sh` | Fails the commit if `dotnet format whitespace --verify-no-changes` finds drift in staged `.cs` files |
| `pre-commit-antipattern.sh` | Fails the commit on `DateTime.Now`/`UtcNow`, `new HttpClient()`, or `async void` in staged `.cs` files |

```bash
# .git/hooks/pre-commit
#!/usr/bin/env bash
bash .codex/hooks/pre-commit-format.sh && bash .codex/hooks/pre-commit-antipattern.sh
```

## Utility scripts

| Script | Usage |
|---|---|
| `pre-build-validate.sh` | `bash .codex/hooks/pre-build-validate.sh .` checks solution structure (`Directory.Build.props` at the root) |
| `post-test-analyze.sh` | `dotnet test PatientBooking.App.slnx 2>&1 \| bash .codex/hooks/post-test-analyze.sh` summarizes results. It does not parse MTP output yet (it reports "All 0 test(s) passed"), so read the MTP `Test run summary` directly |
