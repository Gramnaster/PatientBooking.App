using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.RefreshSession;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

// Anonymous. The caller's access token may already be expired (which is the point of calling this),
// so only the refresh token itself is checked.
internal sealed class RefreshSessionEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/refresh", HandleAsync)
            .WithName("RefreshSession")
            .WithSummary("Exchanges a refresh token for a new token pair.")
            .WithDescription(
                "Rotates a valid refresh token and issues a new access and refresh token pair. Returns 400 on validation errors, 403 when the refresh token is invalid or revoked (auth.invalid-refresh-token), and 409 on concurrent token rotation conflict (database.concurrency-conflict)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Active refresh token to rotate for a new token pair.")] RefreshTokenRequestDto requestDto,
        RefreshSessionHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(requestDto.RefreshToken, ct));
}
