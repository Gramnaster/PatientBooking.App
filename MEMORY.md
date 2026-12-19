# Project Memory

## Tooling

- Keep shared project instructions and knowledge routing in `AGENTS.md`; `CLAUDE.md` (`@AGENTS.md`) and `GEMINI.md` (`@./AGENTS.md`) are import pointers, not policy documents.
- Keep `.claude/skills/` and `.agents/skills/` byte-identical and repo-specific only. A generic skill copied into the repo shadows the newer user-level one in `~/.agents/skills/` (48 stale .NET 10 copies did this until Phase 1).

- For Codex lifecycle hooks on native Windows, use a `commandWindows` PowerShell override; the existing Bash command resolves to WSL and fails with `Bash/Service/CreateInstance/E_ACCESSDENIED` in this environment.
- `PreToolUse` with matcher `Bash` runs before normal console commands. Do not conclude hooks are disabled merely because an agent command runner fails before the hook process starts.
- After changing a project-local hook definition, open `/hooks` in a fresh Codex session and trust the new hash before testing it. Test guard behavior with a fixture payload; never issue the destructive command being guarded.
- In workspace-write mode, the repository `.codex` directory is protected. Use a full-access desktop Codex session for hook-script or hook-config edits.

## Tutorial Authoring

- For `Ultimate-ASPNET-Core-Web-API/RECREATE` runsheet work, treat `00-Recreate-v2.md` as a lesson-authoring contract and `PatientBooking.App` plus historical lessons as read-only evidence; never modify application source unless the user explicitly requests implementation.

## Build

- On SDK 11, `dotnet new tool-manifest` writes `dotnet-tools.json` at the repo root, not `.config/`. Keep the manifest at `.config/dotnet-tools.json` (move it if a new one is created).
- With `TreatWarningsAsErrors`, NuGet audit warnings fail restore. `Microsoft.Data.SqlClient` 7.1.2 and IdentityModel 8.x pull `Microsoft.Bcl.Cryptography` 10.0.2 (NU1903); Infrastructure (owns SqlClient) and Application (references `System.IdentityModel.Tokens.Jwt`) both pin 11.0.1 directly, and restore fails if either pin is dropped. Recheck when SqlClient or the JWT package moves.
- `AnalysisMode=All` re-enables CA2007; it is set to `none` in `.editorconfig` alongside MA0004 (no SynchronizationContext in ASP.NET Core). CA1515 is off only for controllers, background services, and tests (MVC discovery, test DI resolution, xUnit public types).
- CA1307 and CA1865 conflict on `IndexOf(char, int)`; search a span (`text.AsSpan(start).IndexOf('"')`) instead.
