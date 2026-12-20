using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.ForgotPassword;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ForgotPasswordEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/forgot-password", HandleAsync)
            .WithName("ForgotPassword")
            .WithSummary("Emails a password reset link.")
            .WithDescription(
                "Sends a password reset email if an active account matches the address. Always returns 204 for valid requests to prevent account enumeration, and 400 on validation errors."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Email address to receive the password reset link.")] ForgotPasswordDto forgotPasswordDto,
        ForgotPasswordHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(forgotPasswordDto.Email, ct));
}
