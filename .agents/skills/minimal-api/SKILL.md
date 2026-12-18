---
name: minimal-api
description: >
  HTTP endpoints for this repo: today's thin MVC controllers over BaseApiController
  and Result<T>, and the Phase 5 target of one IEndpoint per feature with
  TypedResults, endpoint filters, ProblemDetails, OpenAPI 3.2, and explicit
  authorization. Use when adding, changing, reviewing, or migrating a route.
---

# Endpoints (MVC today, Minimal APIs at Phase 5)

Endpoints stay thin: bind HTTP, call one Application service method, and translate its
`Result`/`Result<T>`. Business rules (double booking, cancellation windows, opening hours) live
in the service or entity, never in the endpoint.

## Current state: MVC controllers

| Piece | Location |
|---|---|
| Controllers | `PatientBooking.Api/Controllers/<Resource>Controller.cs` |
| Result to ProblemDetails mapping | `BaseApiController.ToActionResult` / `MapErrorsToResponse` |
| Boundary validation | `PatientBooking.Api/Filters/ValidationFilter.cs` (FluentValidation, global MVC filter) |
| Unexpected exceptions | `PatientBooking.Api/Handlers/GlobalExceptionHandler.cs` |
| Services and DTOs | `PatientBooking.Api.Application/Services/`, `DTOs/<Area>/`, `Validators/` |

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
- Expected failures come back as `ResultError` codes (`NotFound`, `Conflict`, `Forbid`, ...),
  which `MapErrorsToResponse` turns into RFC 9457 ProblemDetails. Do not catch exceptions here.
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

    private static async Task<Results<NoContent, NotFound, Conflict>> HandleAsync(
        int id, IBookingService bookings, CancellationToken ct) =>
        await bookings.CancelBookingAsync(id, ct) switch
        {
            CancelOutcome.Cancelled => TypedResults.NoContent(),
            CancelOutcome.NotFound => TypedResults.NotFound(),
            CancelOutcome.InsideCutoff => TypedResults.Conflict(),
        };
}
```

- `app.MapEndpoints()` discovers every `IEndpoint` in the assembly; `Program.cs` never lists routes.
- Return `TypedResults` through `Results<...>` so OpenAPI learns each status without `.Produces`.
- Phase 3 replaces string `ErrorCodes` with C# 15 `union`/`closed` outcomes; the switch above is
  then exhaustive with no discard arm.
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
