using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class TwoFactorSetupEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Auth/2fa/setup", HandleAsync)
            .WithName("TwoFactorSetup")
            .WithSummary("Returns the authenticator key and URI for two-factor setup.")
            .WithDescription(
                "Returns the shared authenticator key and otpauth URI so the authenticated caller can enroll an authenticator app. Returns 401 when unauthenticated and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<TwoFactorSetupDto>, ProblemHttpResult>> HandleAsync(
        TwoFactorSetupHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
