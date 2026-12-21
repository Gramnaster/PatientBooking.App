using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.RegisterPasskey;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class RegisterPasskeyEndpoint : IEndpoint
{
    private const int MaxBodyBytes = 32 * 1024;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/auth/passkeys/register", HandleAsync)
            .WithName("RegisterPasskey")
            .WithSummary("Finishes registering a passkey for the caller.")
            .WithDescription(
                "Verifies the credential created for the challenge token from the register options route and stores the passkey. The token is single use and must have been issued to the same caller. Returns 400 on validation errors or when the registration cannot be verified (auth.passkey-registration-failed), 401 when unauthenticated, 404 when the caller's account no longer exists (auth.user-not-found), and 503 when passkey state storage is unavailable (auth.passkeys-unavailable)."
            )
            .WithTags("Auth")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<PasskeySummaryDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Challenge token and the credential returned by the authenticator.")] RegisterPasskeyDto registerPasskeyDto,
        RegisterPasskeyHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(registerPasskeyDto, ct));
}
