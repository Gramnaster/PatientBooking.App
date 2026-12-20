using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.RevokeSession;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class RevokeSessionEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Auth/sessions/{sessionId:int}", HandleAsync)
            .WithName("RevokeSession")
            .WithSummary("Revokes one of the caller's sessions.")
            .WithDescription(
                "Revokes the specified refresh token session owned by the authenticated caller. Returns 400 on route binding failure, 401 when unauthenticated, and 404 when the session does not exist for the caller (auth.session-not-found)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the refresh token session to revoke.")] int sessionId,
        RevokeSessionHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(sessionId, ct));
}
