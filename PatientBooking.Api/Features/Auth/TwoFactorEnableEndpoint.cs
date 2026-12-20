using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class TwoFactorEnableEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/2fa/enable", HandleAsync)
            .WithName("TwoFactorEnable")
            .WithSummary("Enables two-factor sign-in after verifying an authenticator code.")
            .WithDescription(
                "Verifies the submitted TOTP code against the caller's setup key and enables two-factor sign-in, returning recovery codes. Returns 400 on validation errors or invalid authenticator code (auth.invalid-authenticator-code), 401 when unauthenticated, and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<TwoFactorEnabledDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("One-time authenticator code verifying two-factor setup.")] TwoFactorCodeDto codeDto,
        TwoFactorEnableHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(codeDto, ct));
}
