using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.ListPasskeys;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ListPasskeysEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/auth/passkeys", HandleAsync)
            .WithName("ListPasskeys")
            .WithSummary("Lists the caller's passkeys.")
            .WithDescription(
                "Returns the authenticated caller's registered passkeys as base64url credential id, name, and creation time. Public keys and other credential secrets are never returned. Returns 401 when unauthenticated and 404 when the caller's account no longer exists (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<IReadOnlyList<PasskeySummaryDto>>, ProblemHttpResult>> HandleAsync(
        ListPasskeysHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
