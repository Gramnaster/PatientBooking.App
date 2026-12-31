---
paths:
  - "PatientBooking.Api/**"
  - "PatientBooking.Api.Application/**"
  - "PatientBooking.Api.Infrastructure/**"
  - "docker-compose*.yml"
  - "Dockerfile"
description: >
  Secrets, auth, PII and transport baselines.
---

# Security

For audits, reviews and security-sensitive work, apply
`docs/knowledge/security-vulnerability-review-catalog.md`. These rules are baselines, not coverage.

- Secrets: `dotnet user-secrets` in `PatientBooking.Api` locally, environment variables when
  deployed. Never invent, print or ask for a value; give JP the command. Never commit `.env`
  files, real credentials in `appsettings*.json`, or `credentials.json`.
- Validate external input (API, messages, uploads). Parameterize raw SQL.
- Every endpoint is explicitly authorized or anonymous.
- Roles are table-derived JWT claims. Never add `AddRoles` or role tables. No custom auth schemes.
- Reuse of a revoked refresh token revokes the user's active tokens. The 2FA pending token uses a
  separate audience.
- Scope queries by the caller; another user's resource is 404, not 403.
- Keep the global rate-limiter floor. Tighten per route, never loosen it for a test.
- PII columns use `PersonalDataProtector`, equality lookups the HMAC `LookupProtector`.
- `PersonalDataProtector`'s Data Protection purpose is a pinned literal naming the old
  `Domain.Security` namespace. Never change it, or stored PII becomes unreadable.
- The Data Protection key ring (application name `PatientBooking.Api`) must persist in every
  deployment.
- No PII or tokens in logs at Information or below.
- HTTPS with HSTS. CORS lists explicit origins.
