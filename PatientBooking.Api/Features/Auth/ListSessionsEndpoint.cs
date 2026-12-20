using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.ListSessions;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ListSessionsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Auth/sessions", HandleAsync)
            .WithName("ListSessions")
            .WithSummary("Lists the caller's active sessions.")
            .WithDescription(
                "Returns all non-revoked refresh token sessions for the authenticated caller. Returns 401 when unauthenticated."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<IEnumerable<RefreshTokenSessionDto>>, ProblemHttpResult>> HandleAsync(
        ListSessionsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
