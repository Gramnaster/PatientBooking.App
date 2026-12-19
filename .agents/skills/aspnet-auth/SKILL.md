---
name: aspnet-auth
description: >
  Sign-in and authorization for this repo: ASP.NET Core Identity (EF store) with
  JWT Bearer access tokens, hashed rotating refresh tokens, TOTP two-factor with a
  pending token, Google sign-in, table-derived roles (Admin, Employee, Patient),
  lockout, breached-password checks, rate limiting, and Data Protection keys. Use
  when touching login, tokens, roles, account deletion, or access checks.
---

# Authentication and authorization

Identity owns users and passwords; the app issues its own JWTs. Never add a custom password,
token, or session scheme beside these (`AGENTS.md`, Security guardrails).

## Pieces

| Piece | Location |
|---|---|
| Identity, JWT Bearer, Data Protection, rate limiter setup | `PatientBooking.Api/Program.cs` |
| Login, refresh, 2FA, Google, account deletion | `PatientBooking.Api.Application/Features/Auth/<UseCase>/` (token issuing in `Features/Auth/Common/TokenIssuer.cs`) |
| Auth routes | `PatientBooking.Api/Features/Auth/<UseCase>Endpoint.cs` (one `IEndpoint` per route group) |
| Policies | `PatientBooking.Api/Authorization/` (`AuthorizationPolicies.AdminOrEmployee`, registered in `ApiModule.AddApi()`) |
| Settings | `Common/Models/Config/JwtSettings.cs`, `GoogleAuthSettings.cs`, `LookupProtectionSettings.cs` |
| Refresh token entity | `PatientBooking.Api.Domain/RefreshToken.cs` (SHA-256 hash only, `[Timestamp]` row version) |
| Breached passwords | `HaveIBeenPwnedPasswordChecker` (typed `HttpClient`, k-anonymity range API) |

## Tokens

- Access token: JWT signed with `JwtSettings:Key` (HMAC), validated for issuer, audience,
  lifetime, and signing key with `ClockSkew = TimeSpan.Zero`. `OnTokenValidated` rejects tokens
  whose user is missing or soft-deleted, so deletion takes effect before expiry.
- Refresh token: random value returned once, stored as a SHA-256 hash, rotated on every use
  (`ReplacedByTokenHash` keeps the chain). Reuse of a revoked token is the signal to revoke the
  user's active tokens. Logout revocation is idempotent.
- Two-factor: a successful password login for a 2FA user returns a short-lived pending token
  (separate audience) instead of a token pair; `VerifyTwoFactorLoginAsync` validates it like
  JwtBearer would, then accepts a TOTP or a recovery code. Failures count toward lockout.
- Google: the client sends a Google ID token; `GoogleJsonWebSignature` validates it against
  `GoogleAuthSettings` client IDs before the user is found or created.

## Roles

Roles are derived from profile tables, not `IdentityRole` (`ResolveRoleAsync`): a row in
`Admins` means `Admin`, an active `Employees` row means `Employee`, a `Patients` row means
`Patient`. The role becomes a claim in the issued JWT, and endpoints use
`.RequireAuthorization(new AuthorizeAttribute { Roles = "..." })`; clinic-staff routes use the
`AdminOrEmployee` policy, whose handler checks the employee's clinic against the `clinicId` route value. `AddRoles` is not part of the design; do not introduce role
tables.

## Rules for every change

- Every `IEndpoint` route has `.RequireAuthorization(...)` or `.AllowAnonymous()`. Pass roles as an
  `AuthorizeAttribute` or a named policy, never the policy-builder lambda (it hides the route from
  the OpenAPI Bearer transformer).
  `get_endpoint_map` must report 0 unmarked routes.
- Scope data by the caller inside the query (current user's patient ID), and answer 404, not 403,
  for another patient's resource so IDs cannot be probed.
- Identity options stay strict: confirmed email required, 8+ characters with all classes,
  lockout after 5 failures for 5 minutes, lockout for new users.
- Responses for unknown email, wrong password, and unconfirmed email must not reveal which one
  happened beyond what Identity's flow already exposes; keep `FailLockedOut`/`FailWrongPassword`
  style helpers and log without PII at Information level.
- The global fixed-window rate limiter (100/minute per partition) covers auth routes; tighten per
  route rather than loosening globally.
- Data Protection keys persist to the file system under application name
  `PatientBooking.Api`. They also protect encrypted PII columns, so losing the key ring loses
  data: never point it at a throwaway path in a deployed environment.
- Secrets (`JwtSettings:Key`, Google client secret, lookup HMAC key) come from user-secrets or
  environment variables. Give JP the `dotnet user-secrets set` command; never invent a value.

## Known follow-ups (Phase 2)

Phase 2 owns the GoogleAuth/JwtSettings configuration bugs and the HIBP fix listed in
`docs/net11-modernization-handoff.md`. Do not fix them opportunistically in other work.

Hand reviews of this area to the `security-auditor` subagent and use
`.claude/knowledge/security-vulnerability-review-catalog.md`.
