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
- *Pending Phase 5 execution.*
