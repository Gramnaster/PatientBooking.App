using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.ConfirmEmail;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ConfirmEmailEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Auth/confirm-email", HandleAsync)
            .WithName("ConfirmEmail")
            .WithSummary("Confirms an account's email address from the emailed link.")
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromQuery] string userId,
        [FromQuery] string token,
        ConfirmEmailHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(userId, token, ct));
}
