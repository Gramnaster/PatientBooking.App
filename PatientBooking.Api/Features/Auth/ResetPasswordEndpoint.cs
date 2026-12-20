using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ResetPasswordEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/reset-password", HandleAsync)
            .WithName("ResetPassword")
            .WithSummary("Resets a password with the emailed reset token.")
            .WithDescription(
                "Updates the account password using the token from the password reset email. Returns 400 on validation errors, invalid reset token (auth.invalid-reset-token), or identity rejection (auth.identity-rejected), and 404 when the user does not exist (auth.user-not-found)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("User email, reset token, and new password.")] ResetPasswordDto resetPasswordDto,
        ResetPasswordHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(resetPasswordDto, ct));
}
