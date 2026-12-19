# Phase 2 - Extract Infrastructure & Fix Layer/Config Bugs

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- Project graph: **4 production projects with broken layer boundaries** -> **5 clean layers** (`Common` <- `Domain` <- `Application` <- `Infrastructure` <- `Api`) with inward dependencies enforced by project references.
- `PatientBooking.Api.Application` infrastructure coupling: removes `RabbitMQ.Client`, `MailKit`, `MimeKit`, `Google.Apis.Auth`, and `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- `PatientBooking.Api.Domain` infrastructure coupling: removes `Microsoft.EntityFrameworkCore.SqlServer`, `Microsoft.Data.SqlClient`, `Microsoft.EntityFrameworkCore.Tools`, `Microsoft.AspNetCore.DataProtection.Abstractions`, `PatientBookingDbContext`, `Configurations/`, `Migrations/`, and `Security/`.
- Verified Stage 0 correctness bugs fixed: **4 bugs** (`GoogleAuthSettings` unbound, `AbsoluteRefreshSessionDurationInDays` unenforced, HIBP missing on registration, `AP010` missing `AsNoTracking()`) -> **0**.
- Build & Tests: **0 warnings / 0 errors**, **24 / 24 tests passing**.

## Root Causes Observed
1. **Layer-naming drift (`CLAUDE.md:164-172` + `get_project_graph`):**
   - `PatientBooking.Api.Domain` hosts `PatientBookingDbContext.cs`, `Configurations/*`, `Migrations/*` (19 migrations), and `Security/` (`PersonalDataProtector`, `LookupProtector`, `LookupProtectorKeyRing`).
   - `PatientBooking.Api.Application` hosts `Messaging/` (`RabbitMqConnectionProvider`, `RabbitMqEmailPublisher`), `Services/SmtpIdentityEmailSender.cs`, `Services/HaveIBeenPwnedPasswordChecker.cs`, `Services/AdminBootstrapper.cs`, and references `Microsoft.AspNetCore.App` (for `IHttpContextAccessor` and Identity types).
   - Empty scaffold folders remain (`Api/CachePolicies`, `Api/Hubs`, `Api/Middleware`, `Domain/SQL Scripts`, `Common/Constants`, `Common/Models/Extensions|Filtering|Paging`).
2. **Verified configuration and security bugs:**
   - `UsersService.cs:36` injects `IOptions<GoogleAuthSettings>`, and `docker-compose.yml` sets `Authentication__Google__ClientId`, but `Program.cs` never binds `GoogleAuthSettings`.
   - `PatientBooking.Api/appsettings.json:14` configures `AbsoluteRefreshSessionDurationInDays: 30`, but `PatientBooking.Api.Common/Models/Config/JwtSettings.cs` omits that property and `UsersService` never caps refresh session lifetime.
   - `IBreachedPasswordChecker` is only called in `ResetPasswordDtoValidator.cs`, leaving `RegisterUserDto` unchecked against breached passwords.
   - `BookingServices.cs:167` (`GetCurrentPatientAsync`) omits `.AsNoTracking()` (Roslyn MCP `AP010`, high confidence).

## Planned Changes
1. **Extract `PatientBooking.Api.Infrastructure`:**
   - Add `PatientBooking.Api.Infrastructure/PatientBooking.Api.Infrastructure.csproj` to `PatientBooking.App.slnx` and `Dockerfile` (update `COPY` lines so Docker layer caching stays intact).
   - Move `PatientBookingDbContext`, `Configurations/`, `Migrations/`, `Security/` (Data Protection PII/HMAC protectors), `RabbitMqConnectionProvider`, `RabbitMqEmailPublisher`, `SmtpIdentityEmailSender`, `HaveIBeenPwnedPasswordChecker`, Google ID-token verification adapter (`IGoogleTokenValidator`), and `AdminBootstrapper` into `Infrastructure`.
   - Expose `InfrastructureModule.AddInfrastructure(this IServiceCollection, IConfiguration, IHostEnvironment)` (matching `IndustrialHinterlands.App`'s `<Layer>Module.cs` pattern). Keep EF Core migrations assembly wired cleanly (`MigrationsAssembly(...)` if needed, and verify `EmailDeliveryMigrationCompatibilityTests` + `dotnet ef migrations list` work with `--project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api`).
   - **Probe before moving `ApplicationUser`:** Check whether `ApplicationUser` should stay in `Domain` (requiring only `Microsoft.Extensions.Identity.Stores` lightweight package) or move to `Infrastructure` behind an identity abstraction; choose the cleanest path that does not break EF Core migration history or `IdentityDbContext<ApplicationUser>` and log the decision.
2. **Purify `Application` and `Domain` boundaries:**
   - Declare `IPatientBookingDbContext` (or keep EF Core queryable interface in `Application/Abstractions/Persistence/`, following `IndustrialHinterlands.App` where `Application` references `Microsoft.EntityFrameworkCore` only for LINQ projections and zero provider packages) plus `ICurrentUser` (replacing `IHttpContextAccessor` inside `Application` services!) and `IGoogleTokenValidator`.
   - Remove `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, `RabbitMQ.Client`, `MailKit`, `MimeKit`, and `Google.Apis.Auth` from `PatientBooking.Api.Application.csproj`.
   - Delete empty scaffold folders across all projects.
3. **Fix verified bugs & options validation:**
   - Bind `GoogleAuthSettings` via `AddOptions<GoogleAuthSettings>().BindConfiguration("Authentication:Google")` and add `ValidateDataAnnotations().ValidateOnStart()` on critical options (`JwtSettings`, `EmailSettings`, `RabbitMqSettings`, `LookupProtectionSettings`).
   - Add `AbsoluteRefreshSessionDurationInDays` to `JwtSettings` and enforce the absolute refresh session cap in refresh-token rotation (with unit/integration test coverage).
   - Wire `IBreachedPasswordChecker` into registration validation (preserving HIBP resilience timeout/fail-open or documented behavior).
   - Add `.AsNoTracking()` in `BookingServices.GetCurrentPatientAsync` (`AP010` -> `0`).

## Verification Gate (Phase 2)
- Build: `dotnet build PatientBooking.App.slnx` passes with **0 warnings / 0 errors**.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests (Docker Desktop running): Full `PatientBooking.Api.Tests` suite passes (**>= 24 / 24**, including `EmailDeliveryMigrationCompatibilityTests` and all Testcontainers SQL/RabbitMQ/smtp4dev tests).
- EF tooling: `dotnet ef migrations list --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` succeeds cleanly using the local `11.x` tool manifest.
- Roslyn MCP: `get_project_graph` confirms strict inward arrows (`Api` -> `Application` + `Infrastructure`; `Infrastructure` -> `Application` + `Domain`; `Application` -> `Domain` + `Common`; `Domain` -> `Common`), `detect_antipatterns` shows **0 high-confidence findings**, `get_endpoint_map` = **39 endpoints (`0` unmarked)**.

---

## Completed Implementation & Empirical Results (filled at Phase 2 close-out)
Closed 2026-12-19 in session 2 (uncommitted). Session 1 did the implementation. Session 2 ran the remaining gate steps and made one fix, the import order in `EmailTestFixture.cs`. Every result below is `measured`.

| Gate | Result |
|:--|:--|
| Recovery test re-run alone (`dotnet test PatientBooking.App.slnx -- --filter-method "*SqlServerUnavailableThenRecovers*"`) | **1/1 passed**, 35.7s |
| Full suite (`dotnet test PatientBooking.App.slnx`, Docker 29.10.1) | **30/30 passed** (24 baseline + 6 new), 1m 41s. The failing session 1 run took 4m 43s |
| `dotnet build PatientBooking.App.slnx` | **0 warnings / 0 errors** |
| `dotnet format PatientBooking.App.slnx --verify-no-changes` | First run failed with `IMPORTS` in `PatientBooking.Api.Tests/Infrastructure/EmailTestFixture.cs`, because the Phase 2 using swap put `Infrastructure.Email` ahead of `Common.Models.Config`. After sorting: **exit 0** |
| `get_diagnostics` (solution) | **0** |
| `detect_antipatterns confidence=high` | **0** (baseline 1, `AP010`). Medium stays at 18 (11 `AP005`, 7 `AP009`), unchanged from baseline |
| `get_endpoint_map` | **39 endpoints, 0 unmarked** |
| `get_project_graph` | Api → {Application, Infrastructure}; Infrastructure → {Application, Domain}; Application → {Common, Domain}; Domain → Common; Common → none; Tests → Api |
| `dotnet list ... package --vulnerable --include-transitive` | No vulnerable packages in any of the 6 projects |
| `dotnet ef migrations list --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api --no-connect` | **20 migrations**, ending in `20261218155505_AddRefreshTokenSessionExpiry` |
| `dotnet ef migrations has-pending-model-changes` (same projects) | "No changes have been made to the model since the last migration." |

- **Recovery test verdict (`inferred`):** it passed alone and in the full re-run. HEAD predates the uncommitted Phase 1, so `git diff` also shows Phase 1's MA0051 helper extraction in `EmailDeliveryConsumer` and the CA2234/CA1031 fixes in `MessagingTestFixture`. Those were already present when session 1's baseline passed 24/24, which leaves usings as Phase 2's only change to these files. The one failure came during a run that took almost three times as long, so a slow host is the likely trigger. The test's recovery deadline is worth checking if it fails again. Do not weaken its assertion.
- **Startup warning (gate step 5):** the pre-existing `ApplicationUserConfiguration ... could not be instantiated` warning was left alone. It is harmless.
- **Test floor is now 30.** Later phases keep these 30 green.

### Session 1 handoff (2026-12-18/19, closed in session 2: kept as the record of what changed)

**Precondition met (`measured`).** Docker 29.10.1. The baseline `dotnet test PatientBooking.App.slnx` passed **24/24** before any edit.

**Done (all uncommitted):**
- New `PatientBooking.Api.Infrastructure` project (FrameworkReference `Microsoft.AspNetCore.App`, which Identity stores, SignInManager, Data Protection and `IEmailSender<T>` need), added to the slnx and to Dockerfile `COPY`. Files moved with `git mv`; namespaces follow folders:
  - `Persistence/` holds `PatientBookingDbContext` (now also implements `IPatientBookingDbContext`), `Configurations/` and all 19 `Migrations/`.
  - `Security/` holds the PII and HMAC protectors.
  - `Messaging/` holds the RabbitMq provider, publisher and logger extensions.
  - `Email/` holds `SmtpIdentityEmailSender`, which now also implements `IAccountEmailSender`.
  - `Identity/` holds HIBP, `AdminBootstrapper`, and the new `GoogleTokenValidator` and `PasswordSignInChecker`.
  - `InfrastructureModule.AddInfrastructure(services, configuration, environment)` owns the DbContext, the options, Data Protection (literal app name `PatientBooking.Api`), the protectors, SMTP, RabbitMQ, the HIBP typed client with its resilience handler, Google, and the sign-in checker.
- **Application** dropped the FrameworkReference, RabbitMQ, MailKit, MimeKit and Google, and added `Microsoft.EntityFrameworkCore.Relational` 11.0.1. New ports:
  - `Abstractions/Persistence/IPatientBookingDbContext`: only the DbSets Application uses, plus `Database`, `ChangeTracker` and `SaveChangesAsync`. Context-level `Add`/`AddAsync` calls were switched to `DbSet.Add`/`AddAsync`.
  - `Abstractions/Identity/{ICurrentUser (UserId, IpAddress, Origin), IPasswordSignInChecker, IGoogleTokenValidator, GoogleIdentity}`.
  - `Contracts/IAccountEmailSender`.
  - `WebEncoders` replaced by BCL `System.Buffers.Text.Base64Url`.
  - `EmailEnvelope` stays in `Application/Messaging` because the publisher contract and the services need it.
- **Domain** now references only `Microsoft.Extensions.Identity.Stores` 11.0.1.
- **Common**: the empty `<Folder>` items are gone. The config classes gained DataAnnotations.
- **Api**:
  - `Identity/HttpContextCurrentUser` (internal, scoped) implements `ICurrentUser`. `Origin` throws outside a request, as `HttpContext!` did before. It was named `Origin`, not `BaseUrl`, because of CA1056.
  - `Program.cs` calls `AddInfrastructure`, `AddHttpContextAccessor` and `AddScoped<ICurrentUser, ...>`. JwtSettings now uses `AddOptions().BindConfiguration().ValidateDataAnnotations().ValidateOnStart()`.
  - Identity (`AddIdentityApiEndpoints` + EF stores) and the JWT bearer setup stay in `Program.cs`.
  - The unused `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` package was removed; re-add it in Phase 6 for the probes.
  - `Http.Resilience` moved to Infrastructure.
- Empty scaffold folders deleted.
- `Directory.Packages.props`: added Identity.Stores and EF Relational 11.0.1 (both checked on NuGet); removed the DataProtection.Abstractions, EF Tools and HealthChecks.EF pins.
- **NU1903 (`measured`):** `Microsoft.Bcl.Cryptography` is pinned on **both** Infrastructure (it owns SqlClient) **and** Application. Restore failed without the Application pin, because `System.IdentityModel.Tokens.Jwt` pulls 10.0.2.
- **Bugs fixed:**
  1. `GoogleAuthSettings` is bound from `Authentication:Google`. It is optional (no ValidateOnStart), and an empty ClientId fails closed.
  2. `ValidateOnStart` is on Jwt, Email, RabbitMq and LookupProtection.
  3. `JwtSettings.AbsoluteRefreshSessionDurationInDays` is added and enforced.
     - The new nullable column `RefreshToken.SessionExpiresAtUtc` is set at login to `now + AbsoluteRefreshSessionDurationInDays`.
     - Rotation inherits it and caps the replacement's `ExpiresAtUtc` at it, and returns 403 once it has passed.
     - Rows created before the cap (null) start their window at their first rotation.
     - `BuildRefreshToken` now sets `CreatedAtUtc`, which was never set before (`measured`: every row stored `0001-01-01`).
  4. HIBP is wired into registration through the new `Validators/RegisterUserDtoValidator` (breach check only; shape rules stay with Identity).
  5. `.AsNoTracking()` added in `BookingServices.GetCurrentPatientAsync`. Callers only read `patient.Id`.
- **PII purpose pin (critical):** `PersonalDataProtector` used `typeof(...).FullName` as its Data Protection purpose, so the namespace move would have made existing ciphertext unreadable. It is now the literal `"PatientBooking.Api.Domain.Security.PersonalDataProtector"`, guarded by a test.
- **Migration** `20261218155505_AddRefreshTokenSessionExpiry` is additive. Its exact SQL is `ALTER TABLE [RefreshTokens] ADD [SessionExpiresAtUtc] datetimeoffset NULL;`. EF 11 scaffolded the class as `_20261218155505_...`; it was renamed by hand to `AddRefreshTokenSessionExpiry`. EF 11 also regenerated the snapshot in file-scoped style (large whitespace diff).
- **Tests added:**
  - `RegisterAsync_BreachedPassword_ReturnsValidationProblemAndQueuesNothing`
  - `RefreshTokenSessionCapEndpointTests` (3 tests: past cap returns 403, inherited cap, null legacy row)
  - `InfrastructureCompatibilityTests` (legacy protector purpose; Base64Url matches WebEncoders)
  - `BookingEndpointTestFixture` swaps `IBreachedPasswordChecker` for `KnownBreachedPasswordChecker` through `ConfigureTestServices`. Before this, the fixtures would have called live HIBP with `P@ssw0rd1234!`.
  - `BookingProjectionTests` uses a test-local `NoRequestCurrentUser`.

**Verified so far (`measured`):**
- `dotnet build PatientBooking.App.slnx` reports 0 warnings and 0 errors (after the tests were added).
- `has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` reported no changes after the move, and again after the new migration.
- `migrations list` showed all 19 migrations from Infrastructure (before the new migration was added).
- Full `dotnet test`: **29/30 passed**, 4m 43s. All 6 new tests passed. The single failure was `EmailDeliveryConsumerTests.HandleDeliveryAsync_SqlServerUnavailableThenRecovers_AllMessagesEventuallyProcessed`, which reported "Not all 5 messages recovered after SQL Server came back" at `EmailDeliveryConsumerTests.cs:172`. That test uses `MessagingTestFixture`'s hand-built ServiceCollection, not `AddInfrastructure`. Phase 2 changed only usings in the consumer, publisher and fixture, so a timing flake is suspected (`inferred`, not proven).

**Remaining gate steps (all run in session 2, results in the table above):**
1. Re-run the failing test alone. Use `dotnet test PatientBooking.App.slnx -- --filter-method "*SqlServerUnavailableThenRecovers*"` (check the xUnit v3 MTP filter syntax), then re-run the full suite.
   - If it fails repeatedly, diff `EmailDeliveryConsumer.cs` and `MessagingTestFixture.cs` against HEAD (`git diff -M`), and compare the RabbitMq classes' bodies (only namespaces should differ). Stop after 3 tries and report to JP.
   - Never weaken the assertion.
   - Target is **30/30** (24 + 6). Read the MTP `Test run summary` block (lesson 13).
2. `dotnet format PatientBooking.App.slnx --verify-no-changes`.
3. Roslyn MCP checks:
   - `get_diagnostics` = 0
   - `detect_antipatterns confidence=high` = 0 (baseline AP010 was fixed)
   - `get_endpoint_map` = 39 routes with 0 unmarked
   - `get_project_graph` shows Api→{Application, Infrastructure}, Infrastructure→{Application, Domain}, Application→{Domain, Common}, Domain→Common
4. `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` reports none. Re-run `migrations list` (expect 20 migrations) and `has-pending-model-changes`.
5. Optional: the startup warning "ApplicationUserConfiguration ... could not be instantiated" is pre-existing. `ApplyConfigurationsFromAssembly` warns before applying its filter. It is harmless, so leave it or report it.
6. Fill this section with final numbers. Update the handoff index row (Phase 2 DONE), add lessons, and write the Phase 3 prompt.

**Findings to report to JP (not fixed, outside scope):**
- Reset and confirm links take their host from `Request.Host` with `AllowedHosts "*"`. That is host-header poisoning risk, and it predates this phase. `ICurrentUser.Origin` is now the single seam where a configured public URL could replace it; route that change to security-auditor.
- Password `LoginAsync` (without 2FA) issues no refresh token; only 2FA and Google logins do (`UsersService.LoginAsync`). This predates the phase.

**New lessons for the handoff index (draft):**
- Data Protection purposes derived from `typeof(T).FullName` silently break on a namespace move. Pin them as literals.
- EF 11 `migrations add` prefixed the class name with the timestamp, and rewrote the snapshot file-scoped.
- `IEmailSender<TUser>` lives only in the shared framework, not in `Microsoft.Extensions.Identity.Core`.
- NU1903 also affects any project that references `System.IdentityModel.Tokens.Jwt`.
- Editing CRLF working-tree files with Python's default newline handling converts them to LF. Use `newline=''`, or the scratch `replace.py` helper, which preserves line endings.
