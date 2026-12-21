using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyRegisterOptions;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class PasskeyRegisterOptionsEndpoint : IEndpoint
{
    private const int MaxBodyBytes = 1024;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/auth/passkeys/register/options", HandleAsync)
            .WithName("PasskeyRegisterOptions")
            .WithSummary("Starts registering a passkey for the caller.")
            .WithDescription(
                "Returns WebAuthn creation options (user verification required) and a single-use challenge token valid for about 60 seconds. Because a passkey can sign in without two-factor authentication, the caller must confirm currentPassword first; a missing or wrong password returns 401 (auth.invalid-credentials), counts toward lockout like a password login, and stores nothing. Accounts without a password (external sign-in only) cannot enroll until they set one and get 400 (auth.password-confirmation-required). Pass the options to navigator.credentials.create, then send the credential with the token to the register route. Returns 400 when the account has no password, 401 when unauthenticated, 404 when the caller's account no longer exists (auth.user-not-found), and 503 when passkey state storage is unavailable (auth.passkeys-unavailable)."
            )
            .WithTags("Auth")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<PasskeyChallengeResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("The caller's current password. Required; accounts without a password cannot enroll a passkey.")] PasskeyRegisterOptionsDto? passkeyRegisterOptionsDto,
        PasskeyRegisterOptionsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(passkeyRegisterOptionsDto, ct));
}
