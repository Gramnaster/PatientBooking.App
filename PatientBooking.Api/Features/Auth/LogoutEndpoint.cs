using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Logout;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

// Requires the caller's own bearer token, unlike refresh - logout is a deliberate action taken by
// an authenticated session, not a credential-recovery path.
internal sealed class LogoutEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/logout", HandleAsync)
            .WithName("Logout")
            .WithSummary("Revokes the given refresh token.")
            .WithDescription(
                "Revokes the specified refresh token belonging to the authenticated caller. Returns 400 on validation errors and 401 when unauthenticated."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Refresh token to revoke for the current session.")] RefreshTokenRequestDto requestDto,
        LogoutHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(requestDto.RefreshToken, ct));
}
