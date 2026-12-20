using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class TwoFactorDisableEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/2fa/disable", HandleAsync)
            .WithName("TwoFactorDisable")
            .WithSummary("Disables two-factor sign-in for the caller.")
            .WithDescription(
                "Turns off authenticator-based two-factor sign-in for the authenticated caller. Returns 401 when unauthenticated and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        TwoFactorDisableHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(ct));
}
