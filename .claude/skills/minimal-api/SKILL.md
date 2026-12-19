---
name: minimal-api
description: >
  HTTP endpoints for this repo: today's thin MVC controllers over BaseApiController
  and Outcome<T>, and the Phase 5 target of one IEndpoint per feature with
  TypedResults, endpoint filters, ProblemDetails, OpenAPI 3.2, and explicit
  authorization. Use when adding, changing, reviewing, or migrating a route.
---

# Endpoints (MVC today, Minimal APIs at Phase 5)

Endpoints stay thin: bind HTTP, call one Application service method, and translate its
`Outcome`/`Outcome<T>`. Business rules (double booking, cancellation windows, opening hours) live
in the service or entity, never in the endpoint.

## Current state: MVC controllers

| Piece | Location |
|---|---|
| Controllers | `PatientBooking.Api/Controllers/<Resource>Controller.cs` |
| Outcome to ProblemDetails mapping | `BaseApiController.ToActionResult`, status from `AppErrorStatusCodes.For` |
| Boundary validation | `PatientBooking.Api/Filters/ValidationFilter.cs` (FluentValidation, global MVC filter) |
| Unexpected exceptions | `PatientBooking.Api/Handlers/GlobalExceptionHandler.cs` |
| Handlers, DTOs, validators | `PatientBooking.Api.Application/Features/<Area>/<UseCase>/` (shared types in `Features/<Area>/Common/`), registered in `ApplicationModule.cs` |

```csharp
[Route("api/[controller]")]
[ApiController]
[Authorize(Roles = "Patient")]
public class BookingController(IBookingService bookingService) : BaseApiController
{
    [HttpGet("{id:int}")]
    public async Task<ActionResult<GetBookingDto>> GetBookingAsync(int id, CancellationToken ct) =>
        ToActionResult(await bookingService.GetByIdAsync(id, ct));
}
```

- Every controller or action carries `[Authorize]` (roles: `Admin`, `Employee`, `Patient`) or
  `[AllowAnonymous]`. Confirm with `get_endpoint_map`: 0 `unmarked` rows (39 routes at Phase 1).
- Route constraints (`{id:int}`) reject malformed IDs before the action runs.
- Expected failures come back as a closed `AppError` case (`NotFoundError`, `ConflictError`,
  `ForbiddenError`, ...) with a stable `<module>.<reason>` code. `ToActionResult` turns it into
  RFC 9457 ProblemDetails with the code in `extensions.code`. Do not catch exceptions here.
- Writes that clients may retry take an `Idempotency-Key` header (see `BookingController`).
- Until Phase 5, add routes as controller actions. Do not mix single Minimal API endpoints in.

## Phase 5 target: one `IEndpoint` per feature

```csharp
internal sealed class CancelBooking : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapDelete("/api/Booking/{id:int}", HandleAsync)
            .WithName("CancelBooking")
            .WithTags("Booking")
            .RequireAuthorization(policy => policy.RequireRole("Patient"));

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id, IBookingService bookings, CancellationToken ct) =>
        await bookings.CancelBookingAsync(id, ct) switch
        {
            Success => TypedResults.NoContent(),
            AppError error => TypedResults.Problem(
                detail: error.Detail,
                statusCode: AppErrorStatusCodes.For(error),
                extensions: new Dictionary<string, object?> { ["code"] = error.Code }),
        };
}
```

- `app.MapEndpoints()` discovers every `IEndpoint` in the assembly; `Program.cs` never lists routes.
- Return `TypedResults` through `Results<...>` so OpenAPI learns each status without `.Produces`.
- Services return the C# 15 unions `Outcome`/`Outcome<T>` (Phase 3), so the switch above is
  exhaustive with no discard arm, and `AppErrorStatusCodes.For` has no discard arm either. In an
  async method, CA1508 misreads union switch arms as always true: use a one-site `#pragma` with
  that reason. An `AppError` converts to both unions, so never overload a helper on `Outcome` and
  `Outcome<T>`.
- Keep route paths and casing byte-identical to the MVC routes (`/api/Booking/...`). A changed
  path is a breaking change that needs JP's approval.
- `.WithName(...)` on every route; names become OpenAPI operation IDs, so keep them stable.

## Validation and filters (ASP.NET Core 11)

- FluentValidation stays the boundary validator. In Minimal APIs run it from an endpoint filter
  and answer `TypedResults.ValidationProblem(errors)`.
- Built-in `AddValidation()` also supports `AsyncValidationAttribute` and
  `IAsyncValidatableObject`, with localized messages through `AddLocalization()`.
- Endpoint filters now run even when parameter binding fails, so a filter can shape the 400.
- `[ShortCircuit]` (or `.ShortCircuit()`) ends the pipeline right after routing; use it for
  health probes only, never for authorized routes.

## OpenAPI and Scalar

`Microsoft.AspNetCore.OpenApi` 11 emits OpenAPI 3.2 by default (opt back with
`options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1`), marks `[Obsolete]` actions
`deprecated: true`, and describes binary responses as `format: binary`. The Bearer scheme comes
from `OpenApi/BearerSecuritySchemeTransformer.cs`. `MapOpenApi()` and `MapScalarApiReference()`
are public in every environment by choice (solo project, doubles as docs).

## Done for an endpoint

- `get_endpoint_map` shows the intended authorization on every new or moved route.
- Integration tests cover 401, cross-patient 404, valid input, and invalid input
  (`aspnet-testing` skill).
- `dotnet build PatientBooking.App.slnx` stays at 0 warnings.
