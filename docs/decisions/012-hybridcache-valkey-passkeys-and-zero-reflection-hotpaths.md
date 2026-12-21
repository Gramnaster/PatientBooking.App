# ADR-012: HybridCache on Valkey, Passkeys, and Zero-Reflection Hot Paths

## Status

Accepted (2026-12-21, Phase 9)

## Context

Phase 9 adds a shared cache, a fourth sign-in path (passkeys), a stricter auth baseline, and measured hot-path work. Several planned tools did not survive contact with the code, so this record lists what shipped and what was dropped.

1. **Caching.** Clinic catalog reads hit PostgreSQL on every request. `HybridCache` ([ADR 004](004-hybrid-cache-default.md)) gives stampede protection and an L1 in-process tier, but two API instances need a shared L2 for tag invalidation to reach both.
2. **Passkeys.** WebAuthn registration and login need a single-use challenge that survives between two requests, possibly on different instances.
3. **Auth baseline.** Passwords still followed the legacy composition rules, standard password login issued no refresh token, and the legacy `/api/defaultauth` Identity API group exposed a second, unmanaged sign-in surface.
4. **Proxy trust and JWT strictness.** Forwarded headers were accepted from any peer, so a client could spoof `X-Forwarded-For` to dodge the IP rate limiter. JWT validation relied on defaults.
5. **Hot paths.** Clinic detail reads needed several round trips, and JSON used reflection.
6. **Test tooling.** Contract snapshots were wanted for `ProblemDetails` shapes and generated SQL.

## Decision

1. **Valkey 9.2.2-alpine is the HybridCache L2.** `CachingModule.AddCaching` always registers `HybridCache` (2 minute entry expiry, 1 minute local expiry, 256 KB payload cap). When `ConnectionStrings:cache` is set it registers a Valkey-backed `IDistributedCache`; when it is unset the cache runs in-process (L1) only. Valkey runs as `valkey/valkey:9.2.2-alpine` with `--requirepass`, `--maxmemory 128mb`, and `allkeys-lru`. It publishes no port. The Aspire `AppHost` wires it as `AddValkey("cache", ...)` for local runs, and the hand-written Compose files carry it for Dokploy ([ADR 008](008-aspire17-apphost-and-dokploy-compose.md)).
2. **The cache fails open, passkeys fail closed.** A Valkey outage makes `HybridCache` fall back to L1 and the database, so `api` depends on `valkey` with `service_started`, not a health gate. Passkey challenges have no safe fallback (an in-process challenge would break across instances and could be replayed), so the four passkey register and login routes return `503` with code `auth.passkeys-unavailable` when the challenge store is unavailable.
3. **Cache safety invariant.** Cache only clinic catalog and operating-hours read models (invalidated by tag on clinic writes) and ephemeral single-use passkey challenges. Never cache decrypted PII, credentials, or authorization decisions in shared L2 (per `docs/net11-modernization/phase-9.md`).
4. **Raw `Npgsql` in `IClinicReadStore`, not `Dapper.AOT`.** `ClinicReadStore` (Infrastructure, behind the `IClinicReadStore` port) reads a clinic and its operating hours in one SQL statement and one round trip: a `LEFT JOIN` repeats the clinic columns per hours row and keeps a clinic with no hours. `Dapper.AOT` was dropped because its interceptors do not cover the `CancellationToken` overload, so the "AOT" path would silently fall back to reflection while every call here must carry a token.
5. **`EF.CompileAsyncQuery` is skipped.** It throws in the test fixtures, which call `EnableServiceProviderCaching(false)`. A production-only compiled query that tests cannot exercise is worse than the translation cost it saves, so point lookups stay as plain LINQ.
6. **`/api/defaultauth` (`MapIdentityApi`) is removed.** The OpenAPI document is 3.2.0 with 45 operations: the 39 existing ones plus six passkey routes (`GET /api/auth/passkeys`, `DELETE /api/auth/passkeys/{credentialId}`, `POST /api/auth/passkeys/register/options`, `POST /api/auth/passkeys/register`, `POST /api/auth/passkeys/login/options`, `POST /api/auth/passkeys/login`). Every route is explicitly authorized or anonymous. This also retires the cookie-scheme caveat in [ADR 007](007-runtime-async-otel-and-compression.md).
7. **NIST SP 800-63-4 passwords, uniform refresh tokens, step-up enrollment.** `PasswordPolicy.MinimumLength` is 15 and `MaximumLength` is 128, with no forced digit, case, or symbol rules; the HIBP breached-password check stays on. Password, password plus TOTP, Google, and passkey logins all issue a short-lived JWT and a rotating hashed refresh token. Refresh failures share one code (`auth.invalid-refresh-token`). Enrolling a passkey requires the caller's current password (`PasskeyRegisterOptionsDto.CurrentPassword`), so a stolen access token cannot add a durable credential. Step-up fails closed: an external-login-only account with no password cannot enroll a passkey until it sets one, and gets `400 auth.password-confirmation-required`. Password length is counted in Unicode code points, not UTF-16 units.
8. **Forwarded headers and JWT strictness.** `ForwardedHeaders:TrustedProxies` lists the CIDRs allowed to supply `X-Forwarded-*`. It is required outside Development (an empty list there trusts every peer), validated by `ForwardedHeadersSettings`, and skipped when the process only migrates (`--migrate`) or generates OpenAPI at build time. JWT Bearer sets `MapInboundClaims = false` and `ValidAlgorithms = [HmacSha256]`, which blocks `alg: none` and algorithm confusion.
9. **`AllowsCachingPolicies => true` is a standing rule, not shipped code.** The repo has no custom `DefaultAuthorizationPolicyProvider` today (a Grep for `AllowsCachingPolicies` in `*.cs` finds nothing). If one is ever added, it must override `AllowsCachingPolicies` to return `true`, so ASP.NET Core caches combined policies per endpoint instead of rebuilding them on every request.
10. **OAuth 2.1 / BFF boundary.** The API stays a headless JWT Bearer API and an OAuth/OIDC client (Google). It does not host an authorization server (no OpenIddict or Keycloak) for a single-product backend. Any future browser SPA should sit behind a thin backend-for-frontend that holds tokens in `HttpOnly`, `Secure`, `SameSite` cookies instead of `localStorage` (per `phase-9.md`; no BFF exists in this repo).
11. **Plain xUnit golden files, not `Verify.XunitV3`.** `PatientBooking.Api.Tests/GoldenFile.cs` compares output with `Snapshots/<name>.verified.txt` and rewrites them when `UPDATE_SNAPSHOTS=1`. `Verify` was dropped because of its annual SponsorCheck (SC021) renewal friction for a solo project, and the helper is 36 lines.
12. **Benchmarks (`measured`, BenchmarkDotNet short job, project `PatientBooking.Benchmarks`).** In `SourceGenJsonBenchmarks`, source-generated serialization takes about 0.71x the time of default reflection options and about 0.74x of `JsonSerializerDefaults.Web`, with about 33% fewer bytes allocated. Deserialization is within noise. In `HybridCacheBenchmarks`, an L1 hit costs about 630.8 ns and 256 B. Short-job numbers carry wide error bars: read them as direction, not as a guarantee. `HotPathBenchmarks` holds the Phase 8 baseline.

## Consequences

### Positive

- Two API instances share clinic cache entries and tag invalidation, and a Valkey outage costs latency, not availability.
- Passkey challenges are single-use and shared across instances, and the failure mode (`503`) cannot be turned into a bypass.
- One fewer sign-in surface, a smaller OpenAPI contract with no unmarked routes, and one refresh-token behavior across all four sign-in paths.
- Spoofed `X-Forwarded-For` no longer defeats the IP rate limiter.
- Clinic detail reads take one round trip, and JSON on the hot path avoids reflection.

### Negative

- Valkey is a new stateful service to run, secure, and size, and a required `VALKEY_PASSWORD` must be set before deploy.
- Passkey login and enrollment are unavailable while Valkey is down.
- Tag invalidation clears L2 and the writing instance's L1. Other instances' L1 entries (1-minute local TTL) and each instance's `OutputCache` entries stay until their own expiry, so cross-instance staleness is bounded by those windows.
- The `AddIdentityPasskeys` migration needs the manual `--migrate` step on production ([ADR 011](011-ghcr-digest-staging-and-prod-promotion.md)).
- `TRUSTED_PROXY_CIDR` is now required; a wrong CIDR makes the API see Traefik's address as every client.
- Existing 8 to 14 character passwords stay valid until changed, because the minimum applies at registration and reset.
- A hand-written golden-file helper has no semantic diffing, so snapshot review is a plain text diff.

### Mitigations

- `docs/deployment.md` documents `VALKEY_PASSWORD`, `TRUSTED_PROXY_CIDR`, the internal-only Valkey service, and the passkey migration step.
- Startup fails fast on a missing or malformed `ForwardedHeaders:TrustedProxies` outside Development, and Compose fails with `set VALKEY_PASSWORD` or `set TRUSTED_PROXY_CIDR` when either value is missing.
- Entries expire after 2 minutes, so a missed tag invalidation is bounded stale data.
- The passkey and cache test fixtures run against a real Valkey container, including the unset-cache and unavailable-store paths.

### Alternatives considered

- **`Dapper.AOT` with `NpgsqlBatch`:** dropped for the interceptor gap in decision 4.
- **`EF.CompileAsyncQuery`:** dropped for decision 5.
- **In-memory challenge store for passkeys:** breaks across instances and replays; rejected in favor of fail-closed.
- **`Verify.XunitV3`:** richer diffing, but annual sponsorship renewal friction (decision 11).
- **Hosting an authorization server (OpenIddict, Keycloak):** redundant for one product backend (decision 10).
