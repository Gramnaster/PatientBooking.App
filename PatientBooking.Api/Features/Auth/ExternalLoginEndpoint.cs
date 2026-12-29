using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ExternalLoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/external", HandleAsync)
            .WithName("ExternalLogin")
            .WithSummary("Signs in with a Google ID token.")
            .WithDescription(
                "Validates an external provider ID token and signs in or links the matching account. Linking an account whose email was never confirmed confirms it, takes the names from Google and removes its password, because the password may not be the owner's. An existing account is linked only for a Gmail or Google Workspace address, otherwise the caller gets 403 (auth.external-link-not-allowed) and signs in with the password. When the account has two-factor sign-in on, returns requiresTwoFactor and a pendingToken instead of session tokens, completed with POST /api/Auth/2fa/login. Returns 400 on validation, unsupported provider (auth.unsupported-provider), or identity rejection (auth.identity-rejected), 401 on invalid external token (auth.invalid-external-token) or when the account's security state changes during sign-in (auth.invalid-credentials), and 403 when the external email is unverified (auth.external-email-unverified) or the account is deactivated (auth.account-deactivated)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("External provider name and ID token for federated sign-in.")] ExternalLoginDto externalLoginDto,
        ExternalLoginHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(externalLoginDto, ct));
}
