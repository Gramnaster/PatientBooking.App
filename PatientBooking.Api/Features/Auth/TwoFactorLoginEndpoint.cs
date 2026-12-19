using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.TwoFactorLogin;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

// Anonymous: the Bearer value is the pending two-factor token from login, which JwtBearer must not validate.
internal sealed class TwoFactorLoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/2fa/login", HandleAsync)
            .WithName("TwoFactorLogin")
            .WithSummary("Completes a two-factor sign-in with the pending token (as Bearer) and a code.")
            .WithTags("Auth")
            .AllowAnonymous();
    }

    // Reads the header from the request, not a bound parameter, so OpenAPI lists no Authorization parameter.
    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        HttpRequest request,
        [FromBody] TwoFactorCodeDto codeDto,
        TwoFactorLoginHandler handler,
        CancellationToken ct
    )
    {
        string? authorization = request.Headers.Authorization;
        if (
            string.IsNullOrWhiteSpace(authorization) ||
            !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        )
        {
            // ProblemDetails body, as the MVC controller's Unauthorized() produced.
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized);
        }

        var pendingToken = authorization["Bearer ".Length..].Trim();

        return OutcomeResults.ToOk(await handler.HandleAsync(pendingToken, codeDto.Code, ct));
    }
}
