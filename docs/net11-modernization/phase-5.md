# Phase 5 - Minimal APIs Cutover (`IEndpoint` + `TypedResults` + ASP.NET Core 11 Pipeline)

See [../net11-modernization-handoff.md](../net11-modernization-handoff.md) for environment, frozen baselines, hard rules, and carried-forward lessons.

## Target Metrics
- Presentation layer: **5 MVC Controllers (`AddControllers`/`MapControllers`)** -> **0 MVC Controllers**, **100% Minimal APIs** via `IEndpoint` + deterministic `MapEndpoints()` auto-discovery under `PatientBooking.Api/Features/<Feature>/`.
- Return contracts: untyped `ActionResult` / `IActionResult` -> compile-checked `TypedResults` unions (`Results<Ok<T>, ProblemHttpResult>`, `Results<CreatedAtRoute<T>, ProblemHttpResult>`, `Results<NoContent, ProblemHttpResult>`) feeding **OpenAPI 3.2** directly without `[ProducesResponseType]` noise.
- ASP.NET Core 11 Minimal API pipeline: group-level validation filter factory + ASP.NET Core 11 endpoint filter observing parameter-binding 400 failures (`ThrowOnBadRequest = false` for consistent `ProblemDetails` in Development and Production).
- `AP009` missing `CancellationToken` in Auth endpoints: **7 findings** -> **0**.
- Route & auth parity: all **39 routes** preserve exact HTTP methods, paths, status codes, RFC 9457 `ProblemDetails`, and explicit authorization (`0` unmarked routes in `get_endpoint_map`).

## Root Causes Observed
1. **Controllers block ASP.NET Core 11's Minimal API features:**
   - `Program.cs:307-310` wires `AddControllers(options => options.Filters.Add<ValidationFilter>())` and `app.MapControllers()`.
   - `AuthController.cs` has 7 async actions omitting `CancellationToken` (`AP009` at lines 36, 44, 52, 60, 107, 115, 123).
   - `AdminOrEmployeeAttribute.cs` uses a custom MVC `AuthorizationFilter` instead of a standard ASP.NET Core authorization policy.
   - `OpenApi/BearerSecurityRequirementOperationTransformer.cs` inspects endpoint metadata; verify it works cleanly with Minimal API `.RequireAuthorization()` / `.AllowAnonymous()` metadata (not just MVC attributes!).

## Planned Changes
1. **Minimal API Foundation (`ApiModule` + `IEndpoint` + Error/Validation Filters):**
   - Create `PatientBooking.Api/ApiModule.cs` (`AddApi`, `MapApi`) and `IEndpoint` (`void Map(IEndpointRouteBuilder endpoints)`) with deterministic sorted assembly discovery (`MapEndpoints()`), keeping `Program.cs` clean so adding a feature never edits `Program.cs`.
   - Create `PatientBooking.Api/Errors/Problems.cs` mapping the Phase 3 C# 15 `AppError` closed hierarchy exhaustively to `ProblemHttpResult` (with `Extensions["code"]` and `traceId` via `CustomizeProblemDetails`).
   - Add one group-level `RequestValidationFilterFactory` (`AddEndpointFilterFactory`) running registered FluentValidation `IValidator<T>` instances (returning `TypedResults.ValidationProblem(...)` with `code: validation-failed`), plus an **ASP.NET Core 11 binding-failure endpoint filter** that catches 400 parameter-binding errors (with `RouteHandlerOptions.ThrowOnBadRequest = false`) and returns RFC 9457 `ProblemDetails` instead of an empty 400 body.
   - Configure `builder.Services.ConfigureHttpJsonOptions(...)` with `JsonStringEnumConverter` (replacing MVC's `.AddJsonOptions(...)`).
   - Replace `AdminOrEmployeeAttribute` with a named authorization policy (`AuthorizationPolicies.AdminOrEmployee`) registered in `AddAuthorizationBuilder()`.
2. **Migrate All 39 Endpoints to `PatientBooking.Api/Features/`:**
   - `Features/Auth/`: all 19 auth routes under `/api/auth` (preserve exact case-insensitive route paths `/api/Auth/...` or `/api/auth/...` and exact query/header/body contracts; pass `CancellationToken` on every single handler, eliminating all 7 `AP009` findings).
   - `Features/Bookings/`: patient routes under `/api/booking` (4 endpoints, including `[FromHeader(Name = "Idempotency-Key")]` on `POST`) and clinic-scoped booking routes under `/api/clinic/{clinicId:int}/booking` (4 endpoints).
   - `Features/Clinics/`: 7 routes under `/api/clinic` (including operating hours).
   - `Features/Employees/`: 5 routes under `/api/employees`.
   - Give every endpoint `.WithName(...)`, `.WithSummary(...)`, explicit `.RequireAuthorization(...)` or `.AllowAnonymous()`, and `TypedResults` union return types (`Results<...>`).
   - Keep `app.MapGroup("api/defaultauth").ExcludeFromDescription().MapIdentityApi<ApplicationUser>()` untouched unless explicitly retired.
3. **Remove MVC Infrastructure & Verify OpenAPI 3.2:**
   - Delete `Controllers/`, `BaseApiController.cs`, `Filters/ValidationFilter.cs`, `AuthorizationFilters/AdminOrEmployeeAttribute.cs`, and `AddControllers()` / `MapControllers()`.
   - Probe `BearerSecurityRequirementOperationTransformer` against the generated `/openapi/v1.json` document to confirm OpenAPI `3.2.0` emits every route, every status code from `TypedResults` unions, and Bearer security requirements on every authorized route (and omits Bearer on `[AllowAnonymous]` routes).

## Verification Gate (Phase 5)
- Build: `dotnet build PatientBooking.App.slnx` passes with **0 warnings / 0 errors**.
- Format: `dotnet format PatientBooking.App.slnx --verify-no-changes` exits `0`.
- Tests (Docker Desktop running): Full `PatientBooking.Api.Tests` suite passes unmodified (every existing HTTP integration test hits the exact same routes against Minimal APIs and passes).
- Roslyn MCP:
  - `get_endpoint_map` lists all **39 Minimal API endpoints** (`Kind: minimal`), **0 controller endpoints**, **0 unmarked auth routes**.
  - `detect_antipatterns` shows **0 high-confidence findings** and **0 `AP009` findings**.
- OpenAPI 3.2 check: Verify `/openapi/v1.json` renders `"openapi": "3.2.0"` with valid paths, Bearer security schemes, and response schemas (via test or smoke probe; stop `PatientBooking.Api.exe` afterward).

---

## Completed Implementation & Empirical Results (filled at Phase 5 close-out)
Executed 2026-12-19 on `master` on top of `3b9d46b` (Phase 4). Uncommitted.

### What changed
- **Foundation (`PatientBooking.Api/`):** `ApiModule.cs` (`AddApi`: `ConfigureHttpJsonOptions` with `JsonStringEnumConverter`, `ThrowOnBadRequest = false`, `AddProblemDetails` with a `CustomizeProblemDetails` hook, `AddAuthorizationBuilder` with `AuthorizationPolicies.AdminOrEmployee`, OpenAPI with both Bearer transformers; `MapApi`: one `MapGroup(string.Empty)` carrying both filter factories, then `MapEndpoints()`). `Endpoints/IEndpoint.cs`, `Endpoints/EndpointRouteBuilderExtensions.cs` (reflection discovery sorted by `FullName`, ordinal), `Endpoints/OutcomeResults.cs` (`ToOk`, `ToNoContent`), `Errors/Problems.cs` (`For`, `StatusCodeFor`, `Validation`, the 415 writer), `Filters/RequestValidationFilterFactory.cs`, `Filters/BodyAnnotationValidator.cs`, `Filters/BindingFailureFilterFactory.cs`, `Filters/ValidationErrors.cs`, and `Authorization/` (policy name, requirement, and a handler that checks the employee's clinic against the `clinicId` route value).
- **Endpoints:** 37 `internal sealed` `IEndpoint` classes (39 routes; `DeleteAccountEndpoint` and `DeleteUserEndpoint` map the soft and permanent variants) under `Features/{Auth,Bookings,Clinics,Employees}/`. Every route maps a full literal path with `.WithName`, `.WithSummary`, `.WithTags` (same tag names as the controllers), explicit auth, and a `HandleAsync` that takes its Phase 4 slice handler plus `CancellationToken`.
- **`Program.cs`:** `AddControllers`/`AddJsonOptions`/`AddOpenApi`/`AddAuthorization`/`AddProblemDetails` → `AddApi()`; `MapControllers()` → `MapApi()`; `UseStatusCodePages(Problems.WriteUnsupportedMediaTypeAsync)` after `UseExceptionHandler()`. `--migrate`, the Identity API group, JWT, rate limiting, Data Protection, and OpenAPI/Scalar mapping are untouched.
- **Removed:** `Controllers/` (5 controllers, `BaseApiController`, `AppErrorStatusCodes`), `Filters/ValidationFilter.cs`, `AuthorizationFilters/AdminOrEmployeeAttribute.cs`. 814 lines deleted, about 1,560 added.
- **`.editorconfig`:** the CA1515 exemption now covers only `BackgroundServices/`, and `Features/**` disables CA1812 (endpoint classes are created by reflection).
- **Tests:** `AppErrorMappingTests` ported from `BaseApiController` to `OutcomeResults`/`ProblemHttpResult` with the same 8 cases; no other test changed.

### Deviations from the plan
- **No `CreatedAtRoute`.** The create routes returned 200 under MVC, and status codes had to stay identical, so the unions are `Ok<T>` and `NoContent` only.
- **AP009 was already 0.** Phase 4 added `CancellationToken` to the seven `AuthController` actions (handoff lesson 30), so the "7 → 0" target was met before this phase. The cutover kept it at 0.
- **Navigator kind is `minimal-api`**, not `minimal` as the gate text guessed.
- **Extra pipeline pieces** (`BodyAnnotationValidator`, the 415 writer, the `CustomizeProblemDetails` hook) were needed to keep MVC's `[ApiController]` responses (handoff lessons 34 and 35).

### Verification (measured, 2026-12-19)
| Check | Result |
|---|---|
| `dotnet build PatientBooking.App.slnx` | 0 warnings, 0 errors |
| `dotnet format PatientBooking.App.slnx --verify-no-changes` | exit 0 |
| `dotnet test PatientBooking.App.slnx` (Docker running) | total 64, failed 0, succeeded 64 (baseline before the cutover: 64/64) |
| `get_endpoint_map` | 39 endpoints, all `minimal-api`, 0 controller, 0 unmarked |
| `detect_antipatterns` | 0 high; 11 medium, all pre-existing AP005; 0 AP009 |
| `get_diagnostics` | 208 errors, 0 warnings, every one a C# 15 `union`/`closed` parse artifact (lesson 22) |
| `dotnet ef migrations has-pending-model-changes ...` | "No changes have been made to the model since the last migration." |
| Discard arms over `Outcome`/`AppError` | 0 (`^\s*_\s*=>` finds nothing in production code) |
| Line endings | all new and modified files LF |
| Live `/openapi/v1.json` | `openapi: 3.2.0`, 39 operations (none added or missing), Bearer on the same 27 authorized operations and on no anonymous one; exe stopped afterwards |

### Behavior parity (89-probe golden master, before vs after)
- Identical: every status code, `WWW-Authenticate` and `Allow` header, `detail`, and `extensions.code`; 28 responses identical after the probe's normalization.
- Cosmetic: 33 ProblemDetails responses now send `application/problem+json` without `; charset=utf-8`, the same as the existing 429 and 500 responses.
- Additive: validation 400s carry `code: validation-failed` (16 DataAnnotations or binding responses gained only that; the 5 FluentValidation responses also gained `type` and `traceId`).
- Malformed-JSON 400s (8) keep the same `$`-path message and lose MVC's redundant "The <param> field is required." entry.
- Rate limiting: the old controllers carried no `[EnableRateLimiting]`, `[DisableRateLimiting]`, `[RequestSizeLimit]`, `[EnableCors]`, or `[Consumes]`, and `Program.cs` defines only the global limiter, so no per-route policy was lost (checked with `git show HEAD:` on each controller).
- Pre-existing and untouched: the password-reset email links to `GET /api/auth/reset-password`, but that route is POST only.

### OpenAPI diff, explained
operationIds and summaries added; 204 replaces MVC's mis-documented 200 on no-content routes; `DayOfWeek` and `LineItemType` are string enums, matching the wire format; request bodies are `required: true` and list only `application/json` (MVC also listed `text/json` and `application/*+json`); responses list only `application/json`; `Idempotency-Key` and the confirm-email query values are `required: true`; the path parameter `sessionid` is now `sessionId`; the Booking XML docs are kept, and the `GET /api/Booking` 200 description no longer contains the garbled cref signature.

### Not verified
- A `text/json` request body now gets 415 instead of being accepted (inferred from the OpenAPI content types; no client is known to send it).
- No permanent integration test signs in as an employee. A temporary after-only probe (deleted) did: own clinic 200, unassigned clinic empty 403, missing booking 404 `bookings.not-found`, soft-deleted employee 403. That matches the old filter, whose failures were all `ForbidResult` behind `[Authorize]`.
