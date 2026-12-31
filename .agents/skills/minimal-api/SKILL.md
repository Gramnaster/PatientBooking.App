---
name: minimal-api
description: >
  This repo's HTTP endpoint conventions: one IEndpoint per feature, TypedResults from
  Outcome, group-level filters, ProblemDetails, explicit auth. Use when adding, changing,
  or reviewing a route.
---

# Endpoints

Bind HTTP, call one slice handler, translate its `Outcome`. Business rules stay in the handler
or entity. No MVC.

Where: `PatientBooking.Api/Features/<Area>/` (`internal sealed`, one per feature),
`ApiModule.cs`, `Endpoints/OutcomeResults.cs`, `Errors/Problems.cs`, `Filters/`,
`Authorization/`, `Handlers/GlobalExceptionHandler.cs`; handlers and validators in
`PatientBooking.Api.Application/Features/`.

```csharp
endpoints.MapDelete("/api/Clinic/{id:int}", HandleAsync)
    .WithName("DeleteClinic").WithSummary("Deletes a clinic (Admin).").WithTags("Clinic")
    .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
```

- Map the full literal route. Paths and casing stay stable; changing one needs JP's approval.
- Keep a route's status codes (do not turn a 200 into `Created`).
- Name `[FromBody]` parameters as validators and clients expect; a missing value is reported
  under that name. Headers: `[FromHeader(Name = "Idempotency-Key")]`.
- Filters are group-level. Never add validation filters per endpoint.
- `ThrowOnBadRequest = false`: only missing-value binding failures reach endpoint filters.
  Malformed JSON is answered before them, and `CustomizeProblemDetails` adds
  `code: validation-failed`. `UseStatusCodePages` gives empty 401, 403, 404 and 415 a
  ProblemDetails body.
- XML docs on `HandleAsync` reach OpenAPI only when it is `internal`, not `private`.
- Switches over `Outcome`/`AppError` have no discard arm. CA1508 misreads union arms in async
  methods, so `OutcomeResults` switches in non-async helpers. An `AppError` converts to both
  unions, so never overload a helper on `Outcome` and `Outcome<T>`.
- `.ShortCircuit()` is for health probes only.

Done: `get_endpoint_map` shows the intended auth, `docs/openapi/v1.json` lists the route, tests
follow `.claude/rules/testing.md`, and the build has 0 warnings.
