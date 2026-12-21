---
paths:
  - "PatientBooking.Api/**"
  - "PatientBooking.Api.Application/**"
  - "PatientBooking.Api.Infrastructure/**"
  - "docker-compose*.yml"
  - "Dockerfile"
description: >
  Enforces security best practices for .NET applications including secrets
  management, input validation, auth patterns, and OWASP compliance.
---

# Security Rules

For audits, code reviews, and security-sensitive feature work, read and apply
`docs/knowledge/security-vulnerability-review-catalog.md`. Its surface inventory and evidence states
are the reusable review contract; the rules below are mandatory baselines, not complete scan coverage.

## Secrets Management

- **Never hardcode secrets in source code.** Use `dotnet user-secrets` in `PatientBooking.Api` locally and environment variables (Dokploy) when deployed. Hardcoded secrets end up in git history and are nearly impossible to fully remove. Never invent, print, or ask for a secret value; give JP the exact `dotnet user-secrets set` command.

```csharp
// DO
var conn = builder.Configuration.GetConnectionString("PatientBookingDbConnectionString");

// DON'T
var conn = "Server=prod;Password=hunter2";
```

- **Never commit `.env` files, `appsettings.Development.json` with real credentials, or `credentials.json`.** Add them to `.gitignore`.

## Input Validation

- **Validate all external input at system boundaries.** API endpoints, message handlers, and file uploads are trust boundaries. Use FluentValidation or the built-in validation attributes before data reaches domain logic.
- **Use parameterized queries — never string concatenation for SQL.** EF Core parameterizes by default, but raw SQL, Dapper, and ADO.NET require explicit parameterization.

```csharp
// DO
db.Database.SqlQuery<Order>($"SELECT * FROM Orders WHERE Id = {id}");
// EF Core interpolation is parameterized — the above is safe

// DON'T
db.Database.ExecuteSqlRaw("SELECT * FROM Orders WHERE Id = '" + id + "'");
```

## Authentication and Authorization

- **Always add `[Authorize]` or `[AllowAnonymous]` explicitly on every endpoint (`.RequireAuthorization(...)` / `.AllowAnonymous()` on Minimal APIs).** Ambiguous auth is a security hole. Never rely on a global default without also making intent explicit at the endpoint level.

```csharp
// DO
[Authorize(Policy = "AdminOnly")]
public sealed class AdminController : ControllerBase { }

[AllowAnonymous]
app.MapGet("/health", () => Results.Ok());

// DON'T — unmarked endpoint inherits whatever the global default is
app.MapGet("/orders", GetOrders);
```

## Transport and Data Protection

- **Use HTTPS everywhere.** Enforce via HSTS in production. Redirect HTTP to HTTPS. No exceptions.

```csharp
app.UseHsts();
app.UseHttpsRedirection();
```

- **Use Data Protection API for encrypting user data at rest.** Never roll your own encryption. Personal columns go through `PersonalDataProtector` and equality lookups through the HMAC `LookupProtector`. The Data Protection key ring (application name `PatientBooking.Api`) must persist in every deployed environment: losing it makes encrypted PII unreadable.
- **CORS: explicit origins only, never wildcard in production.** `AllowAnyOrigin()` in production exposes your API to every domain on the internet.

```csharp
// DO
builder.Services.AddCors(o => o.AddPolicy("Web", p =>
    p.WithOrigins("https://app.example.com")
     .AllowAnyMethod()
     .AllowAnyHeader()));

// DON'T
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin()));
```

## Endpoint posture

- **Role checks are table-derived.** `Admin`, `Employee`, and `Patient` come from profile tables, issued as JWT role claims, and enforced with `[Authorize(Roles = ...)]`. `get_endpoint_map` must report 0 unmarked routes.
- **Hide other users' resources.** Scope queries by the caller and answer 404, not 403, for another patient's booking.
- **Keep the global rate limiter.** Tighten per route; never loosen the global fixed window to make a test pass.

## Logging

- **Do not log PII at Information level or below.** Emails, names, IP addresses, and tokens must stay at `Debug` level at most, and only in development. Production log aggregators are often broadly accessible, making PII in logs a compliance liability.
