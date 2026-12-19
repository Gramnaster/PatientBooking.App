---
name: minimal-api
description: >
  HTTP endpoints for this repo: one IEndpoint per feature under PatientBooking.Api/Features/,
  discovered by MapEndpoints(), returning TypedResults unions built from Outcome/Outcome<T>,
  with group-level binding and validation filters, ProblemDetails with extensions.code,
  OpenAPI 3.2, and explicit authorization. Use when adding, changing, or reviewing a route.
---

# Endpoints (Minimal APIs)

Endpoints stay thin: bind HTTP, call one slice handler, and translate its `Outcome`/`Outcome<T>`.
Business rules (double booking, cancellation windows, opening hours) live in the handler or
entity, never in the endpoint. Phase 5 moved all 39 routes off MVC; there are no controllers.

## Where things live

| Piece | Location |
|---|---|
| Endpoints | `PatientBooking.Api/Features/<Area>/<UseCase>Endpoint.cs` (`internal sealed`, one per feature) |
| Discovery | `Endpoints/IEndpoint.cs`, `Endpoints/EndpointRouteBuilderExtensions.cs` (`MapEndpoints()`, sorted by full name) |
| Composition | `ApiModule.cs`: `AddApi()` (JSON enums as strings, `ThrowOnBadRequest = false`, ProblemDetails, authorization policies, OpenAPI) and `MapApi()` (one group with both filter factories) |
| Outcome to HTTP | `Endpoints/OutcomeResults.cs` (`ToOk`, `ToNoContent`), `Errors/Problems.cs` (`For`, `StatusCodeFor`, `Validation`) |
| Boundary validation | `Filters/RequestValidationFilterFactory.cs` (body DataAnnotations, then FluentValidation `IValidator<T>`) |
| Binding failures | `Filters/BindingFailureFilterFactory.cs` (missing body, header, or query value: 400 ValidationProblem, or 415 when a body arrives with no Content-Type) |
| Authorization policies | `Authorization/` (`AuthorizationPolicies.AdminOrEmployee` + its handler) |
| Unexpected exceptions | `Handlers/GlobalExceptionHandler.cs` |
| Handlers, DTOs, validators | `PatientBooking.Api.Application/Features/<Area>/<UseCase>/`, registered in `ApplicationModule.cs` |

```csharp
internal sealed class DeleteClinicEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Clinic/{id:int}", HandleAsync)
            .WithName("DeleteClinic")
            .WithSummary("Deletes a clinic (Admin).")
            .WithTags("Clinic")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id,
        DeleteClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
```

- Map the full literal route (no route-prefix groups), so `get_endpoint_map` resolves every path.
  Paths and casing stay byte-identical (`/api/Booking/...`); a changed path needs JP's approval.
- Every route carries `.WithName` (the OpenAPI operationId, keep it stable), `.WithSummary`,
  `.WithTags`, and explicit auth: `.AllowAnonymous()`, `.RequireAuthorization()`,
  `.RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" })`, or a named policy such as
  `AuthorizationPolicies.AdminOrEmployee`. Never the policy-builder lambda overload: it adds no
  `IAuthorizeData`, so `BearerSecurityRequirementOperationTransformer` drops Bearer from OpenAPI.
  Confirm with `get_endpoint_map`: 39 `minimal-api` rows, 0 `unmarked`.
- `HandleAsync` takes the slice handler (resolved from DI, no attribute) and `CancellationToken`
  last, and returns `Results<Ok<T>, ProblemHttpResult>` or `Results<NoContent, ProblemHttpResult>`.
  Keep the status codes the route already has: do not switch an existing 200 to `Created`.
- Body parameters carry `[FromBody]` and keep the name the validators and clients expect; the
  binding filter reports a missing value under that name. Headers use
  `[FromHeader(Name = "Idempotency-Key")]` (see `CreateBookingEndpoint`).
- XML docs on `HandleAsync` reach OpenAPI only when the method is `internal`: the XML comment
  generator skips `private` members.
- Expected failures come back as a closed `AppError` case with a stable `<module>.<reason>` code.
  `Problems.For` turns it into RFC 9457 ProblemDetails with `extensions.code`; type, title, and
  `traceId` come from `IProblemDetailsService`. Do not catch exceptions here.
- Switches over `Outcome`/`AppError` have no discard arm. In an async method, CA1508 misreads union
  switch arms as always true, which is why `OutcomeResults` switches in non-async helpers. An
  `AppError` converts to both unions, so never overload a helper on `Outcome` and `Outcome<T>`.

## Validation and filters (ASP.NET Core 11)

- `RequestValidationFilterFactory` runs once per endpoint that has a `[FromBody]` parameter:
  body DataAnnotations (plus implicit required for non-nullable references) first, then every
  registered `IValidator<T>`. Failures answer `TypedResults.ValidationProblem` with
  `code: validation-failed`. Endpoints never add validation filters one by one.
- With `ThrowOnBadRequest = false`, only missing-value binding failures reach endpoint filters
  (status already 400). Malformed JSON is answered by the framework before filters run; a
  `CustomizeProblemDetails` hook adds `code: validation-failed` to those for `IEndpoint` routes.
  Empty 401, 403, 404, and 415 responses (auth challenges, unmatched routes, non-JSON Content-Type)
  get a ProblemDetails body from `UseStatusCodePages` (`Problems.WriteEmptyStatusProblemAsync`);
  405 and other statuses stay empty.
- Built-in `AddValidation()` also supports `AsyncValidationAttribute` and
  `IAsyncValidatableObject`; this repo does not use it, so FluentValidation stays the one source.
- `[ShortCircuit]` (or `.ShortCircuit()`) ends the pipeline right after routing; use it for
  health probes only, never for authorized routes.

## OpenAPI and Scalar

`Microsoft.AspNetCore.OpenApi` 11 emits OpenAPI 3.2 by default (opt back with
`options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1`), marks `[Obsolete]` actions
`deprecated: true`, and describes binary responses as `format: binary`. The Bearer scheme comes
from `OpenApi/BearerSecuritySchemeTransformer.cs`; `BearerSecurityRequirementOperationTransformer.cs` adds the requirement to every operation with `IAuthorizeData` and no `IAllowAnonymous`. `MapOpenApi()` and `MapScalarApiReference()`
are public in every environment by choice (solo project, doubles as docs).

## Done for an endpoint

- `get_endpoint_map` shows the intended authorization on every new or moved route.
- `/openapi/v1.json` lists the route with its operationId, status codes, and Bearer only if authorized.
- Integration tests cover 401, cross-patient 404, valid input, and invalid input
  (`aspnet-testing` skill).
- `dotnet build PatientBooking.App.slnx` stays at 0 warnings.
