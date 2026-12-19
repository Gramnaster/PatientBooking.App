# Phase 1 - Skills, Agent Kit & Build Baseline Refresh

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- Shadowed skills in `.agents/skills/`: **48 stale (.NET 10)** -> **0 shadowed**, byte-identical sync with lean `.claude/skills/`.
- Shared/global web skills (`jp-claude-plugins/plugins/dotnet-web-api` and `~/.claude/skills/`): **0 .NET 11 / C# 15 hits** -> accurate .NET 11 / C# 15 / ASP.NET Core 11 / EF Core 11 guidance.
- Unused NuGet packages: **8 unused (+ EF Core in `Api.Common`)** -> **0 unused** (keep EF HealthChecks for Phase 6).
- Compiler/analyzer warnings: **8 warnings** (`TreatWarningsAsErrors=false`, `AnalysisMode=recommended`) -> **0 warnings / 0 errors** under `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`.
- SDK/tooling pins: no `global.json`, global `dotnet-ef` `10.0.10` -> `global.json` (SDK `11.0.100`, MTP runner) + local `.config/dotnet-tools.json` with `dotnet-ef` `11.x`.

## Root Causes Observed
1. **Stale and shadowed skills:**
   - `.agents/skills/` still holds 48 skills from `2026-08-27`, shadowing 13 newer `~/.agents/skills/` entries (`modern-csharp`, `migrate`, `error-handling`, `minimal-api`, `dependency-injection`, `verify`, etc.).
   - `.claude/dotnet-claude-kit-SOURCE.md` is pinned to `dotnet-claude-kit` (`2026-07-25`); `../IndustrialHinterlands.App/.claude/dotnet-agent-kit-SOURCE.md` is already on `dotnet-agent-kit` `v0.15.0` (`2026-12-01`) with canonical `AGENTS.md`, fixed Windows `post-edit-format.ps1` hooks, and `scout` agent.
   - `.claude/knowledge/dotnet-whats-new.md` is frozen at Feb 2026 (`.NET 10 / C# 14`) with pre-release extension syntax; `.claude/rules/testing.md` shows commercial FluentAssertions (`.Should()`) and xUnit v2 `Task InitializeAsync()`; `.claude/rules/architecture.md` conflicts with `CLAUDE.md`.
   - `C:\Users\jocvi\src\jp-claude-plugins\plugins\dotnet-web-api\skills\` (34 skills) has `0` .NET 11/C# 15 matches; `~/.claude/skills/` (`error-handling`, `minimal-api`, `dependency-injection`) still target .NET 10.
2. **Build & package baseline drift:**
   - `Directory.Build.props` sets `TreatWarningsAsErrors=false` and `AnalysisMode=recommended`; `<TargetFramework>` and `<LangVersion>` are duplicated across 5 `.csproj` files.
   - `Directory.Packages.props` pins unused packages (`Dapper`, `Asp.Versioning.Mvc`, `Asp.Versioning.Mvc.ApiExplorer`, `Microsoft.Extensions.Caching.Hybrid`, `Microsoft.AspNetCore.Mvc.NewtonsoftJson`, `Microsoft.AspNetCore.JsonPatch`) and older patch lines (`EF Core`/`Identity` `11.0.0`, `Serilog.AspNetCore` `10.0.0`, `OpenTelemetry.*` `1.17.0`, `Scalar.AspNetCore` `2.16.16`).
   - `PatientBooking.Api/PatientBooking.Api.csproj:37-43` has a stale comment about pinning `Microsoft.OpenApi` below `3.x`.
   - `PatientBooking.Api.Common/PatientBooking.Api.Common.csproj` references `Microsoft.EntityFrameworkCore` with zero EF usage.
   - 8 `MA0051` warnings exist in `UsersService.cs` (`L60`, `L644`), `AdminBootstrapper.cs` (`L12`), `EmployeeService.cs` (`L53`), `BookingServices.cs` (`L259`), `EmailDeliveryConsumer.cs` (`L44`, `L117`), and `EmailOutboxDispatcher.cs` (`L41`).

## Planned Changes
1. **Repo agent kit refresh (model on `../IndustrialHinterlands.App`):**
   - Make `AGENTS.md` canonical and turn `CLAUDE.md` (and `GEMINI.md`) into thin import pointers (`@AGENTS.md` / `@./AGENTS.md`), preserving every operational rule from `CLAUDE.md` (Dokploy deployment knowledge, RabbitMQ outbox knowledge, solo scope, Roslyn MCP preferences) and recording the new architecture target (Minimal APIs + Clean Architecture + Vertical Slices).
   - Remove the 48 shadowed copies from `.agents/skills/`, keep only lean repo-specific skills synced identically between `.claude/skills/` and `.agents/skills/` (`verify`, `checkpoint`, `wrap-up`, `workflow-mastery`, `tutorial-author`, plus project-local `minimal-api`, `ef-core`, `aspnet-auth`, `aspnet-testing`, `dream-pass`, `audit-usage` adapted from `IndustrialHinterlands.App` for SQL Server + JWT + RabbitMQ).
   - Refresh `.claude/rules/` (`workflow.md`, `coding-style.md`, `packages.md`, `testing.md`, `security.md`, `error-handling.md`, `architecture.md`), `.claude/agents/` (add `scout.md` and mirror to `.agents/agents/` + `.codex/agents/`), `.claude/hooks/` + `.codex/hooks/` + `.agents/hooks/` (port fixed `post-edit-format.ps1` with relative `--include` and remove `--no-verify` suggestions), and `.claude/dotnet-agent-kit-SOURCE.md`.
   - Replace `.claude/knowledge/dotnet-whats-new.md` with full `.NET 11` / `C# 15` / `ASP.NET Core 11` / `EF Core 11` coverage (including C# 15 `union`, `closed`, extension indexers, collection expression `with(...)`, labeled `break`/`continue`, `runtime-async=on`, JSON unions & JSONL, `FullJoin`, SignalR auth refresh & cancelable invocations, Minimal API binding-failure filters, `AsyncValidationAttribute` / `IAsyncValidatableObject`, validation localization, `[ShortCircuit]`, OpenAPI 3.2 default + `[Obsolete]` + binary + SSE `itemSchema` + HTTP `QUERY`, `mcpserver` template, native OTel `Microsoft.AspNetCore`, `zstd` compression, EF Core 11 complex-type keys/indexes/lambda chaining, to-one join pruning, `MaxByAsync`/`MinByAsync`, SQL Server full-text/vector/hybrid search, `dotnet ef database update <Name> --add`).
2. **Shared plugin & user-level skill updates:**
   - Update `C:\Users\jocvi\src\jp-claude-plugins\plugins\dotnet-web-api\skills\` (focusing on `minimal-api`, `ef-core`, `openapi`, `opentelemetry`, `error-handling`, `testing`, `security-scan`, `migrate`, `scalar`, `logging`, `configuration`) and `C:\Users\jocvi\.claude\skills\` (`modern-csharp`, `error-handling`, `minimal-api`, `dependency-injection`, `migrate`) so none contradict `.NET 11` / `C# 15`. Keep `~/.agents/skills/` consistent if not symlinked (check link status first).
   - Note in the close-out report the exact `claude plugin marketplace update jp-local` command for JP to run.
3. **Build, package, and tooling baseline tightening:**
   - Add `global.json` pinning SDK `11.0.100` (`rollForward: latestFeature`) and `"test": { "runner": "Microsoft.Testing.Platform" }`.
   - Create `.config/dotnet-tools.json` and install `dotnet-ef` `11.x` locally.
   - Centralize `<TargetFramework>net11.0</TargetFramework>`, `<LangVersion>15.0</LangVersion>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `<WarningLevel>9999</WarningLevel>`, and `<AnalysisMode>All</AnalysisMode>` in `Directory.Build.props`; remove redundant per-`.csproj` overrides (keeping test-project `NoWarn` for `CA1707;CA1711` and migration analyzer exclusions in `.editorconfig`).
   - Remove the 6 unused packages (`Dapper`, `Asp.Versioning.Mvc`, `Asp.Versioning.Mvc.ApiExplorer`, `Microsoft.Extensions.Caching.Hybrid`, `Microsoft.AspNetCore.Mvc.NewtonsoftJson`, `Microsoft.AspNetCore.JsonPatch`) and `Api.Common`'s `Microsoft.EntityFrameworkCore` reference; keep `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` for Phase 6 (drop `AspNetCore.HealthChecks.UI.Client` unless explicitly kept). Remove the stale `Microsoft.OpenApi` 2.x comment in `PatientBooking.Api.csproj`.
   - Bump Microsoft 11.0.x, Serilog, OpenTelemetry, Scalar, and Testcontainers packages to latest stable 11.x/compatible versions verified via `dotnet package search` / NuGet restore.
   - Fix all warnings surfaced by `AnalysisMode=All` + `TreatWarningsAsErrors=true` (including the 8 `MA0051` long-method warnings via small private helper extractions; keep runtime behavior identical).

## Verification Gate (Phase 1)
- Skills audit: PowerShell check confirms `.agents/skills/` has `0` shadowed user skills and matches `.claude/skills/` 1-to-1; `.claude/knowledge/dotnet-whats-new.md` and updated plugin/user skills reference `.NET 11` / `C# 15`.
- Build: `dotnet build PatientBooking.App.slnx` passes with **0 warnings / 0 errors** under `TreatWarningsAsErrors=true` and `AnalysisMode=All`.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests: `dotnet test PatientBooking.App.slnx --list-tests` (verifying `global.json` MTP runner) lists all **24 tests**; if Docker Desktop is running, execute the full 24-test suite and record pass count (if Docker Desktop is stopped, state that explicitly).
- Roslyn MCP: `get_diagnostics` = `0`, `get_endpoint_map` = `39` endpoints (`0` unmarked).

---

## Completed Implementation & Empirical Results (filled at Phase 1 close-out)

Closed 2026-12-18 on `chore/user-level-skills` (uncommitted; commits left to JP).

### Results vs target

| Metric | Before | After | Evidence |
|:--|:--|:--|:--|
| Stale skills in `.agents/skills/` | 48 (.NET 10) | 0 stale copies; 11 repo skills, hash-identical to `.claude/skills/` (15 files, 0 diffs) | PowerShell hash compare (`measured`) |
| Repo names that override user-level skills | 13 | 2 on purpose (`minimal-api`, `verify`, project-specific content), documented in `AGENTS.md` | name compare (`measured`) |
| Shared skills with .NET 11 guidance | 0 | plugin `dotnet-web-api` 1.1.0: 21 skill files edited (7 with explicit .NET 11 / C# 15 / EF Core 11 sections); user-level: 6 files | grep (`measured`) |
| Unused packages | 8 + EF Core in `Api.Common` | 0 (removed Dapper, Asp.Versioning.Mvc + ApiExplorer, Caching.Hybrid, Mvc.NewtonsoftJson, JsonPatch, HealthChecks.UI.Client, Common's EF Core) | `Directory.Packages.props` |
| Build warnings | 8 (`TreatWarningsAsErrors=false`, recommended) | **0 warnings / 0 errors** (`--no-incremental`, `TreatWarningsAsErrors=true`, `WarningLevel=9999`, `AnalysisMode=All`) | `dotnet build` (`measured`) |
| Format | not gated | `dotnet format --verify-no-changes` exit 0 | (`measured`) |
| Vulnerable packages | not gated | none in any project (`--include-transitive`) | (`measured`) |
| Tests | 24 via `.exe` | **24/24 passed** via `dotnet test PatientBooking.App.slnx` on MTP (net11.0 x64, 0 failed, 0 skipped, 1m 47s, Docker 29.10.1) | `dotnet test` (`measured`) |
| Roslyn MCP | 0 diagnostics, 39 endpoints | 0 diagnostics; 39 endpoints, 0 unmarked | `get_diagnostics`, `get_endpoint_map` (`measured`) |
| EF model | — | `has-pending-model-changes`: no changes (get-only navigations are safe) | local `dotnet-ef` 11.0.1 (`measured`) |

### What changed

1. **Agent kit:** `AGENTS.md` canonical; `CLAUDE.md`/`GEMINI.md` import it. Hooks, `.codex/`, `.agents/hooks`, `.gemini/settings.json`, and `scout` (Claude, Codex, Antigravity, Gemini) ported from `IndustrialHinterlands.App`; `.claude/dotnet-agent-kit-SOURCE.md` and `-LICENSE` replace the `dotnet-claude-kit` files. Rules rewritten for this repo; `workflow.md` added. `.claude/knowledge/dotnet-whats-new.md` covers .NET 11, with `(verify)` markers on ASP.NET Core 11 details not yet exercised here.
2. **Build:** `global.json` (SDK 11.0.100, `latestFeature`, MTP), `.config/dotnet-tools.json` (`dotnet-ef` 11.0.1), `Directory.Build.props` owns TFM/LangVersion/analysis settings; `.csproj` duplicates removed. Packages bumped to the latest stable compatible versions (Microsoft/EF Core 11.0.1, OpenTelemetry 1.22.0, Scalar 3.6.0, Testcontainers 4.17.0, xunit.v3 4.0.4, and others). `Microsoft.Bcl.Cryptography` 11.0.1 pinned for NU1903.
3. **Analyzer fixes (behavior unchanged):** CA2227 get-only collection navigations, CA2234 relative `Uri`s in tests, CA2000 logger-factory disposal, CA1307/CA1865 span search, scoped `SuppressMessage` for DI-activated types (CA1812), EF rowversion and `Result.Errors` arrays (CA1819), otpauth URI (CA1056), `Program` (CA1515), and host-boundary `catch` blocks (CA1031). `.editorconfig` sets CA2007 and CA1062 to `none` with reasons.
4. **MA0051 extractions (limits 120 lines / 80 statements):** `AdminBootstrapper`, `UsersService` (register, two-factor login), `EmailDeliveryConsumer`, and `EmailOutboxDispatcher` keep named private helpers with the same order, results, and exceptions. `BookingServices.CreateBookingBodyAsync` keeps one helper, `ValidateAppointmentSlotAsync` (future-time, clinic, and operating-hours checks), so the retry loop, `BuildBookingAsync`, both `SaveChangesAsync` calls, and `CommitAsync` stay together in one method. A follow-up pass inlined the thin wrappers again: `EmployeeService` (`ToResultErrors`, `ActiveClinicExistsAsync`; the file is now identical to `8815d6c`) and `BookingServices` (`AddNewBookingAsync`, `HasPriorBookingAtClinicAsync`, `EnqueueConfirmationForPatientAsync`). One reorder remains: booking UTC normalization now precedes the future-time check, which is equivalent because `DateTimeOffset` comparison is instant-based (`inferred`), and the 24-test run passed with it (`measured`).

### Deviations and open items

- **Tests verified after cleanup:** the first close-out could not run the suite (Docker Desktop stopped). After the wrapper inlining, `dotnet test PatientBooking.App.slnx` passed 24/24 (`measured`). The run logs a pre-existing EF warning that `ApplicationUserConfiguration` has no parameterless constructor; `OnModelCreating` excludes it from the assembly scan and applies it by hand, and neither file changed in Phase 1.
- **Hook gap:** `.claude/hooks/post-test-analyze.sh` reports "All 0 test(s) passed" for MTP output, so it does not parse the `dotnet test` summary on this runner. Read the MTP `Test run summary` block directly until the hook is fixed.
- **External change kept:** `.editorconfig` MA0051 limits (120 lines / 80 statements) were added by JP during the phase, not by the agent.
- **Spec correction:** "EF Core 11 lambda chaining" in Planned Changes is an EF Core 10 feature; the knowledge file and skills record it that way. ASP.NET Core 11 native telemetry is tracing only.
- **Deferred:** MailKit/MimeKit 5, `Microsoft.Data.SqlClient` 8, `Serilog.Sinks.File` 8, and analyzer package bumps (Roslynator 5.1, Sonar, Meziantou, SharpSource, curb), each as its own change.
- **JP action:** run `claude plugin marketplace update jp-local` to load `dotnet-web-api` 1.1.0. `jp-claude-plugins` is not a git repo; a pre-edit copy of the plugin and user skills sits in the session scratchpad only.
