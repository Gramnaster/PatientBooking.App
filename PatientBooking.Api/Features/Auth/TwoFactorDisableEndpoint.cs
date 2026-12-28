using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class TwoFactorDisableEndpoint : IEndpoint
{
    private const int MaxBodyBytes = 2048;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/2fa/disable", HandleAsync)
            .WithName("TwoFactorDisable")
            .WithSummary("Disables two-factor sign-in for the caller.")
            .WithDescription(
                "Turns off authenticator-based two-factor sign-in for the authenticated caller and revokes their refresh tokens. The caller must confirm currentPassword first; a wrong password returns 401 (auth.invalid-credentials), counts toward lockout like a password login, and changes nothing. Accounts without a password (external sign-in only) get 400 (auth.password-confirmation-required) until they set one. Returns 400 on validation errors or when the account has no password, 401 when unauthenticated, and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("The caller's current password. Required; accounts without a password must set one first.")] TwoFactorDisableDto twoFactorDisableDto,
        TwoFactorDisableHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(twoFactorDisableDto, ct));
}
