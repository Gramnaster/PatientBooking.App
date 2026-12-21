using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLoginOptions;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class PasskeyLoginOptionsEndpoint : IEndpoint
{
    private const int MaxBodyBytes = 1024;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/auth/passkeys/login/options", HandleAsync)
            .WithName("PasskeyLoginOptions")
            .WithSummary("Starts a passkey sign-in.")
            .WithDescription(
                "Returns usernameless WebAuthn request options (user verification required) and a single-use challenge token valid for about 60 seconds. No account is named, so the response does not reveal which accounts exist. Pass the options to navigator.credentials.get, then send the credential with the token to the login route. Returns 503 when passkey state storage is unavailable (auth.passkeys-unavailable)."
            )
            .WithTags("Auth")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<PasskeyChallengeResponseDto>, ProblemHttpResult>> HandleAsync(
        PasskeyLoginOptionsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
