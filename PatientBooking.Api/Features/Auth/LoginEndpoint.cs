using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class LoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/login", HandleAsync)
            .WithName("Login")
            .WithSummary("Signs in with email and password.")
            .WithDescription(
                "Authenticates with email and password, returning an access/refresh token pair or a pending two-factor challenge token when 2FA is enabled. Returns 400 on validation errors, 401 on invalid credentials (auth.invalid-credentials), and 403 when the email is not confirmed (auth.email-not-confirmed)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Email and password credentials for sign-in.")] LoginUserDto loginUserDto,
        LoginHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(loginUserDto, ct));
}
