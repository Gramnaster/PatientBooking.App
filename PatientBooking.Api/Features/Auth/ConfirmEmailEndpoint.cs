using System.ComponentModel;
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
            .WithDescription(
                "Validates the emailed confirmation token and marks the account email as confirmed. Returns 400 on invalid confirmation token (auth.invalid-confirmation-token) or identity rejection (auth.identity-rejected), and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromQuery][Description("Identifier of the user account to confirm.")] string userId,
        [FromQuery][Description("URL-encoded email confirmation token sent to the user.")] string token,
        ConfirmEmailHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(userId, token, ct));
}
