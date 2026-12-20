using System.ComponentModel;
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
            .WithDescription(
                "Verifies the authenticator or recovery code against the pending two-factor token supplied in the Authorization: Bearer header and issues a full token pair. Returns 400 on validation errors, 401 on missing Bearer pending token, invalid pending session (auth.two-factor-session-invalid), or invalid code (auth.invalid-two-factor-code), and 403 when the account is locked (auth.account-locked)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .AllowAnonymous();
    }

    // Reads the header from the request, not a bound parameter, so OpenAPI lists no Authorization parameter.
    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        HttpRequest request,
        [FromBody][Description("Two-factor authenticator or recovery code to complete sign-in.")] TwoFactorCodeDto codeDto,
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
