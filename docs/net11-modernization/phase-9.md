# Phase 9 - .NET 11 Platform Speed, HybridCache + Valkey 9.2, Data-Access Pipelining & Auth Security Modernization

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## 1. Context & Settled Decisions
- **Why this lands BEFORE SignalR (Phase 10), RabbitMQ (Phase 11), and Kafka (Phase 12):**
  1. Establishes HTTP `JsonSerializerContext`, `HybridCache` + `valkey/valkey:9.2.2-alpine`, `NpgsqlBatch` / `Dapper.AOT`, and `Verify.XunitV3` before adding 3 new distributed subsystems, eliminating retrofits.
  2. Immediately supplies Phase 10's SignalR hub with a live Valkey instance for its optional Redis backplane and caches clinic schedules before live boards and waitlist workers query them.
  3. Upgrades Auth to the **2026 NIST SP 800-63-4 / OWASP bar** across all 4 sign-in paths (Password, Password + optional TOTP 2FA, Google OIDC, and **FIDO2 Passkeys**) in one cohesive pass.
- **Cache store locked (`valkey/valkey:9.2.2-alpine`):** BSD-3-Clause (no AGPLv3 copyleft), ~25 to 150 MiB RAM on Alpine, 100% RESP + Lua parity with `IDistributedCache`, `HybridCache` L2, `GETDEL`, and SignalR Pub/Sub backplanes.
- **Peak JIT + Dynamic PGO performance (no Native AOT compromises):** Keep `.NET 11` Tiered JIT + Dynamic PGO (faster steady-state throughput than AOT on long-running web servers). Eliminate reflection and LOH allocations *under JIT* so Dynamic PGO optimizes tight, zero-reflection code paths, and prove every gain against Phase 8's `BenchmarkDotNet` baseline.
- **Stateless Passkeys on `.NET 11.0.1` (`measured` in `Microsoft.AspNetCore.Identity.xml`):**
  - `SignInManager.MakePasskey*` stores WebAuthn challenges in cookies. Because `PatientBooking.App` is a **stateless JWT Bearer API**, use `.NET 11`'s lower-level **`IPasskeyHandler<ApplicationUser>`** directly:
    - `MakeCreationOptionsAsync(PasskeyUserEntity, HttpContext)` -> `PasskeyCreationOptionsResult { CreationOptionsJson, AttestationState }`
    - `PerformAttestationAsync(PasskeyAttestationContext { HttpContext, CredentialJson, AttestationState })`
    - `MakeRequestOptionsAsync(ApplicationUser?, HttpContext)` -> `PasskeyRequestOptionsResult { RequestOptionsJson, AssertionState }`
    - `PerformAssertionAsync(PasskeyAssertionContext { HttpContext, CredentialJson, AssertionState })` -> `PasskeyAssertionResult<ApplicationUser>`
  - Persist the serialized `AttestationState` / `AssertionState` (using `.NET 11`'s built-in `IdentityJsonSerializerContext`) in **Valkey** under a CSPRNG opaque challenge ID (`60 s` TTL) and consume it atomically with **`GETDEL`** so challenges are strictly single-use, replay-proof, and multi-instance safe with zero cookie middleware. On verified assertion, issue the existing JWT + rotating refresh token through `TokenIssuer`.
- **NIST SP 800-63-4 (Rev. 4) Auth Modernization (`measured` gaps closed in Phase 9):**
  - **Password policy ([Program.cs](../../PatientBooking.Api/Program.cs)):** Replace legacy 8-character forced character-class composition rules (`RequireDigit`, `RequireUppercase`, `RequireLowercase`, `RequireNonAlphanumeric`) with passphrase-friendly **`RequiredLength = 15`** (update `RegisterUserDtoValidator` and `ResetPasswordDtoValidator` to match, and keep `HaveIBeenPwnedPasswordChecker` active so breached passwords are always rejected).
  - **Refresh-token parity fix ([LoginHandler.cs](../../PatientBooking.Api.Application/Features/Auth/Login/LoginHandler.cs)):** Standard non-2FA password login currently calls `tokenIssuer.CreateAccessTokenAsync(user, ct)` and omits a refresh token, while [TwoFactorLoginHandler.cs](../../PatientBooking.Api.Application/Features/Auth/TwoFactorLogin/TwoFactorLoginHandler.cs) and Google login already call `tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct)`. Switch `LoginHandler` to `IssueTokenPairAsync` so all 4 sign-in flows (Password, Password+TOTP, Google, Passkey) uniformly issue short-lived JWT + rotating hashed refresh tokens with reuse detection, session listing, and revocation (zero `LoginResponseDto` schema break).
  - **OAuth 2.1 / BFF boundary (ADR `010`):** Keep `PatientBooking.App` as a headless JWT Bearer API acting as an OAuth/OIDC *client* (never host a redundant OpenIddict/Keycloak Authorization Server for a single-product backend). Document that any future browser SPA consuming `PatientBooking.App` should sit behind a thin BFF using `HttpOnly`, `Secure`, `SameSite` cookies rather than storing JWTs in `localStorage`.
  - **Option C Compose discipline (ADR 008):** `AppHost.cs` wires Valkey for local Aspire runs; root `docker-compose.yml` is hand-edited after JP approves the exact diff (no `aspire publish`).
- **Cache safety invariant (`Correctness > Security > Performance > Simplicity`):** Never cache decrypted PII, user credentials, or cross-user authorization decisions in shared Valkey L2. Cache only clinic catalog / operating-hours read models (tag-invalidated on every clinic write) and ephemeral single-use Passkey challenges.

## 2. Target Metrics
- **Cache image:** `valkey/valkey:9.2.2-alpine` (`--maxmemory 128mb --maxmemory-policy allkeys-lru`, ~25 to 150 MiB RAM, zero public `6379` port).
- **Packages (verified from NuGet `.nuspec` 2026-12-19; re-check patches at Phase 9 start):**
  - `Microsoft.Extensions.Caching.Hybrid` (`11.1.0`, `net11.0`)
  - `Aspire.Hosting.Valkey` (`17.0.2`) in `PatientBooking.AppHost`
  - `Aspire.StackExchange.Redis.DistributedCaching` (`17.0.2`, `net11.0`, provides `IDistributedCache` + `IConnectionMultiplexer` + health check + OTel) in `PatientBooking.Api.Infrastructure`
  - `Dapper` (`2.1.100`) + `Dapper.AOT` (`1.1.0`, Apache-2.0) in `PatientBooking.Api.Infrastructure`
  - `Microsoft.IO.RecyclableMemoryStream` (`4.0.1`, MIT) in `PatientBooking.Api.Infrastructure`
  - `Testcontainers.Redis` (`4.17.0`, running `valkey/valkey:9.2.2-alpine`) + `Verify.XunitV3` (`33.9.4`, `net11.0` + `xunit.v3.extensibility.core 4.0.4`) in `PatientBooking.Api.Tests`
- **Database Migration:** 1 clean additive migration (`AddIdentityPasskeys`) upgrading Identity to `IdentitySchemaVersions.Version3` (`AspNetUserPasskeys`). Zero changes to existing tables.
- **REST Surface:** 39 existing routes stay byte-identical + **6** new explicitly authorized Passkey routes (**45** total, 0 unmarked):
  - `POST /api/auth/passkeys/register/options` (`.RequireAuthorization()`)
  - `POST /api/auth/passkeys/register` (`.RequireAuthorization()`)
  - `GET /api/auth/passkeys` (`.RequireAuthorization()`)
  - `DELETE /api/auth/passkeys/{credentialId}` (`.RequireAuthorization()`, base64url credential ID)
  - `POST /api/auth/passkeys/login/options` (`.AllowAnonymous()`, auth rate-limited)
  - `POST /api/auth/passkeys/login` (`.AllowAnonymous()`, auth rate-limited, returns standard JWT + rotating refresh token)
- **Measured Perf Improvements:** `BenchmarkDotNet` proves reduced ns/op and allocated bytes for source-generated HTTP JSON vs reflection, `Dapper.AOT` + `NpgsqlBatch` multi-query clinic reads (1 SQL round trip vs multiple), and `HybridCache` L1 hit latency.

## 3. Planned Changes

1. **Valkey + `HybridCache` + `OutputCache` (`AppHost`, `Infrastructure`, `Application`, `Api`):**
   - Add `AddValkey("cache").WithImageTag("9.2.2-alpine")` to `PatientBooking.AppHost/AppHost.cs` with parameterized password (`VALKEY_PASSWORD`) and bounded memory (`--maxmemory 128mb --maxmemory-policy allkeys-lru`). Do not block API startup on Valkey health (`service_started` in Compose; fail-open L1 fallback if Valkey is briefly unreachable, while Passkey challenge endpoints fail closed with `503` when the challenge store is unavailable).
   - Register `builder.AddRedisDistributedCache("cache")` (from `Aspire.StackExchange.Redis.DistributedCaching 17.0.2`) and `builder.Services.AddHybridCache(...)`.
   - Wrap read-only clinic catalog & operating-hours queries (`GetClinic`, `GetAllClinics`, clinic schedule reads) in `HybridCache.GetOrCreateAsync` with tags `["clinics", $"clinic:{clinicId}"]` and call `RemoveByTagAsync` post-commit in `CreateClinic`, `UpdateClinic`, and `DeleteClinic`. Colocate cache key builders and tag-invalidation constants right inside `Features/Clinics/Common/` (avoiding a central global `CacheService`).
   - Enable `AddOutputCache()` with strong `ETag` / `If-None-Match` (`304`) on anonymous/public clinic catalog endpoints only (never on authenticated PII responses).

2. **Zero-Reflection Serialization & Hot-Path Data Access (`Api`, `Infrastructure`):**
   - Add `ApiJsonSerializerContext : JsonSerializerContext` (`[JsonSerializable]` for all request/response DTOs and `ProblemDetails` / `HttpValidationProblemDetails`) and register via `ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonSerializerContext.Default))` (keeping reflection fallback only if OpenAPI tooling requires it, zero reflection on runtime hot paths).
   - Add `EF.CompileAsyncQuery` for repeated point lookups (`ActiveUserAuthCheck`, `ClinicExistsById`, `RefreshTokenLookup`).
   - Add a narrowly scoped read adapter (`IClinicReadStore` in `Application/Abstractions/Persistence/`, implemented in `Infrastructure` with **`[DapperAot]`** + **`NpgsqlBatch`**) that fetches clinic details + operating hours + summary slot counts in **1 PostgreSQL wire round trip** (guarded by Phase 8's static SQL boundary scanner). Add a small `SqlFilters.Where(params string?[] filters)` helper so optional filter queries omit unset predicates rather than writing `@p IS NULL OR col = @p`, letting PostgreSQL cache index-using prepared plans under `MaxAutoPrepare`.
   - Introduce `RecyclableMemoryStreamManager` singleton for pooled UTF-8 serialization buffers (reused across Phases 10 to 12 for outbox, SignalR, and Kafka payloads).
   - Audit auth handlers (`Register`, `Login`, `ResetPassword`, `GoogleLogin`) so pooled Npgsql connections and transactions are NEVER held open across CPU-heavy password hashing or external HTTP calls (HIBP / Google token verification).
   - Audit and eliminate remaining boxing `ILogger.Log*` calls in favor of `[LoggerMessage]` source-generated loggers.

3. **Native `.NET 11` Passkeys, NIST SP 800-63-4 Passwords & Uniform Refresh Tokens (`Infrastructure`, `Application`, `Api`):**
   - Set `options.Stores.SchemaVersion = IdentitySchemaVersions.Version3` in Identity registration; generate additive migration `AddIdentityPasskeys` (`AspNetUserPasskeys`). Revisit `/api/defaultauth` (`MapIdentityApi`, Lesson 50) compatibility with `Version3` and confirm with JP before changing any existing route.
   - Update `IdentityOptions.Password` ([Program.cs](../../PatientBooking.Api/Program.cs)) and matching FluentValidation password rules to NIST SP 800-63-4: `RequiredLength = 15`, `RequireDigit = false`, `RequireUppercase = false`, `RequireLowercase = false`, `RequireNonAlphanumeric = false`, keeping `HaveIBeenPwnedPasswordChecker` and lockout active. Update any test seed passwords shorter than 15 characters cleanly.
   - Update [LoginHandler.cs](../../PatientBooking.Api.Application/Features/Auth/Login/LoginHandler.cs) to call `await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct)` so standard non-2FA password logins issue rotating refresh tokens identically to TOTP 2FA, Google, and Passkey logins. Keep existing optional TOTP 2FA endpoints untouched and green.
   - Configure `IdentityPasskeyOptions` (`ServerDomain` derived from validated `App:PublicBaseUrl` host, `ValidateOrigin` matching `App:PublicBaseUrl` + `Cors:AllowedOrigins`, `UserVerificationRequirement = "required"`, `AuthenticatorTimeout = 60s`).
   - Implement `IPasskeyChallengeStore` in `Infrastructure` backed by Valkey `STRING SET EX 60` + atomic **`GETDEL`** (single-use consumption; never re-readable after first attempt).
   - Implement the 6 vertical slices under `Features/Auth/Passkeys/` calling `IPasskeyHandler<ApplicationUser>` and `UserManager<ApplicationUser>` (`AddOrUpdatePasskeyAsync`, `GetPasskeysAsync`, `RemovePasskeyAsync`), checking lockout / email confirmation / soft-deletion before issuing tokens via `TokenIssuer.IssueTokenPairAsync`, and mapping all failures to `Outcome`/`AppError` (zero discard arms; login failures share `auth.invalid-credentials` to prevent enumeration).
   - **Proxy & JWT Boundary Hardening:**
     - Replace permissive forwarded-header defaults with an explicit `TrustedProxies` configuration helper (`System.Net.IPNetwork`, `KnownProxies.Clear()`, `KnownIPNetworks.Clear()`, loopback + explicit `ForwardedHeaders:TrustedProxies` CIDRs, `ForwardLimit = null`) so clients cannot spoof `X-Forwarded-For` to bypass IP rate limits behind Dokploy/Traefik.
     - Tighten `JwtBearerOptions`: set `MapInboundClaims = false`, `RequireSignedTokens = true`, `RequireExpirationTime = true`, and an explicit `TokenValidationParameters.ValidAlgorithms` allowlist matching the configured signing algorithm (blocking `alg: none` and algorithm confusion).
     - Record in ADR `010` that any future custom `DefaultAuthorizationPolicyProvider` subclass must override `AllowsCachingPolicies => true` so ASP.NET Core caches combined policies per endpoint rather than rebuilding them on every HTTP request.

4. **Tests, Snapshots & Benchmarks:**
   - **Passkey, NIST password & uniform-session integration tests:**
     - Deterministic synthetic WebAuthn ECDSA P-256 authenticator fixtures in `PatientBooking.Api.Tests` covering registration attestation -> stored passkey listing -> assertion login issuing valid JWT + rotating refresh token -> replay rejection (`GETDEL` proves second use fails `401`) -> cross-origin rejection -> UV-absent rejection -> locked/deleted user rejection -> passkey removal.
     - Password-login parity test proving non-2FA login now returns a rotating refresh token that rotates cleanly, appears in `GET /api/Auth/sessions`, and triggers reuse revocation if replayed.
     - NIST SP 800-63-4 test proving a 15-char lowercase passphrase succeeds (no forced symbol/digit/uppercase), a < 15-char password fails `400`, and a breached password still fails via HIBP.
     - Existing optional TOTP 2FA suite stays 100% green alongside Passkeys.
   - **Cache & pipelining tests (`Testcontainers.Redis` running `valkey/valkey:9.2.2-alpine`):**
     - `HybridCache` stampede test (20 concurrent requests for cold clinic execute DB factory exactly once) + tag invalidation on `UpdateClinic` / `DeleteClinic`.
     - Assert `NpgsqlBatch` + `Dapper.AOT` clinic read executes in 1 observed SQL round trip and matches EF Core projection byte-for-byte.
   - **Approval snapshots (`Verify.XunitV3 33.9.4`):** Snapshot canonical `ProblemDetails` shapes (`400`, `401`, `403`, `404`, `405`, `409`, `429`) and key generated SQL statements to catch unintended contract or query regressions.
   - **`BenchmarkDotNet` delta run:** Compare Phase 9 (`JsonSerializerContext`, `Dapper.AOT`, `EF.CompileAsyncQuery`, `HybridCache` L1) directly against Phase 8 baselines and record exact ns/op and B/op improvements.

5. **Hand-Written Compose Update (Approval Gate) & ADR `010`:**
   - Update `docker/dev.compose.yaml` and `.env.example` / `docker/.env.dev.example` with `valkey/valkey:9.2.2-alpine` (`--maxmemory 128mb --maxmemory-policy allkeys-lru`, `${VALKEY_PASSWORD}`).
   - Present the exact hand-written diff adding `valkey` to root `docker-compose.yml` (no public `6379`, `${VALKEY_PASSWORD}`, `api` depending on `valkey: service_started`) and **stop for JP's approval** before editing root `docker-compose.yml`.
   - Write `docs/decisions/010-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md` and update `AGENTS.md`, `aspnet-auth` skill (both copies), and `docs/deployment.md`.

## 4. Verification Gate (Phase 9)
1. `dotnet build PatientBooking.App.slnx -c Release` -> **0 warnings / 0 errors**.
2. `dotnet format PatientBooking.App.slnx --verify-no-changes` -> exit `0`.
3. `dotnet ef migrations has-pending-model-changes --project PatientBooking.Api.Infrastructure --startup-project PatientBooking.Api` -> no changes.
4. `dotnet test PatientBooking.App.slnx` -> all Phase 8 tests + `ArchUnitNET` + `Verify.XunitV3` snapshots + Passkey registration/assertion/replay tests + `HybridCache` stampede/invalidation + `NpgsqlBatch`/`Dapper.AOT` 1-trip tests pass.
5. `BenchmarkDotNet` run shows measurable ns/op and allocation reduction vs Phase 8 baseline.
6. Navigator: `get_endpoint_map` -> **45** `minimal-api` routes, **0 unmarked auth**; `detect_antipatterns` -> 0 high, 0 `AP009`.
7. `/openapi/v1.json` -> `3.2.0`, 45 operations; stop `PatientBooking.Api.exe`.
8. Aspire local smoke (`aspire start --non-interactive --isolated`): Postgres + Valkey `9.2.2-alpine` + RabbitMQ + smtp4dev + API healthy; cache hit/miss and Passkey spans visible in Aspire Dashboard; `aspire stop` cleanly afterward.
9. Approved root `docker-compose.yml` passes `docker compose -f docker-compose.yml config --quiet` and `docker build -t patientbooking-api:verify .`; clean Linux `dotnet/sdk:11.0` container check passes 0/0; 0 discard arms; 0 vulnerable packages; skills parity; pure LF.

---

## Completed Implementation & Empirical Results (filled at Phase 9 close-out)
- **Status:** DONE (2026-12-21, commit `4d574a0`, CI run `50826717480`, live on both staging and production).
- **Verification (`measured`):** `357/357` tests green on Testcontainers (PostgreSQL `18.7-alpine`, RabbitMQ, Valkey `9.2.2-alpine`, smtp4dev), `0` warnings / `0` errors, `docs/openapi/v1.json` at OpenAPI `3.2.0` with **45** explicitly authorized `minimal-api` operations (`0` unmarked).
- **Shipped architecture & deviations (recorded in [ADR 012](../decisions/012-hybridcache-valkey-passkeys-and-zero-reflection-hotpaths.md)):**
  - `HybridCache 11.1.0` + `valkey/valkey:9.2.2-alpine` L2 (fail-open cache, fail-closed passkeys returning `503 auth.passkeys-unavailable`) + `OutputCache` for anonymous clinic GETs; `RecyclableMemoryStreamManager` (`4.0.1`) registered singleton.
  - Raw `Npgsql` `ClinicReadStore` (`IClinicReadStore`) instead of `Dapper.AOT` (dropped because interceptors skip `CancellationToken` overloads); plain LINQ instead of `EF.CompileAsyncQuery` (dropped because test fixtures set `EnableServiceProviderCaching(false)`).
  - `.NET 11` Passkeys (`AddIdentityPasskeys` migration, stateless `IPasskeyHandler`, Valkey single-use challenges, password step-up enrollment), NIST SP 800-63-4 length-only passphrases (15 to 128 code points), uniform rotating refresh tokens across all 4 sign-in paths, `/api/defaultauth` (`MapIdentityApi`) removed, `ForwardedHeaders:TrustedProxies` CIDRs required outside Development, JWT `MapInboundClaims = false` + HS256-only `ValidAlgorithms`.
  - Plain xUnit `GoldenFile.cs` (`Snapshots/*.verified.txt`, `UPDATE_SNAPSHOTS=1`) instead of `Verify.XunitV3`.
  - `BenchmarkDotNet` (`SourceGenJsonBenchmarks` & `HybridCacheBenchmarks`): source-generated JSON ~0.71x default reflection time and ~33% fewer bytes allocated; `HybridCache` L1 hit ~630.8 ns / 256 B.
  - Staging (`staging-api.industrialhinterlands.cloud`, `docker-compose.staging.yml`, auto-migrating) and production (`api.industrialhinterlands.cloud`, root `docker-compose.yml`, manual `--migrate`) both verified on `4d574a0` with `valkey/valkey:9.2.2-alpine`, `VALKEY_PASSWORD`, and `TRUSTED_PROXY_CIDR=10.0.1.0/24`.
