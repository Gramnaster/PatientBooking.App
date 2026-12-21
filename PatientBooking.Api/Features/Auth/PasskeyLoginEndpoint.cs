using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLogin;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class PasskeyLoginEndpoint : IEndpoint
{
    private const int MaxBodyBytes = 32 * 1024;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/auth/passkeys/login", HandleAsync)
            .WithName("PasskeyLogin")
            .WithSummary("Signs in with a passkey.")
            .WithDescription(
                "Verifies the credential for the challenge token from the login options route and returns an access/refresh token pair. Lockout, confirmed-email, and deleted-account gates are enforced as in password sign-in; failed passkey assertions do not count toward lockout. A verified passkey with user verification counts as the full authentication factor, so accounts with two-factor authentication enabled receive tokens directly and no pending two-factor token. Returns 400 on validation errors, 401 for every other failure (auth.invalid-credentials), and 503 when passkey state storage is unavailable (auth.passkeys-unavailable)."
            )
            .WithTags("Auth")
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Challenge token and the credential returned by the authenticator.")] PasskeyLoginDto passkeyLoginDto,
        PasskeyLoginHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(passkeyLoginDto, ct));
}
