using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.ResendConfirmation;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ResendConfirmationEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/resend-confirmation", HandleAsync)
            .WithName("ResendConfirmation")
            .WithSummary("Resends the email confirmation link.")
            .WithDescription(
                "Resends the account confirmation email if an unconfirmed account matches the address. Always returns 204 for valid requests, and 400 on validation errors."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Email address to resend the confirmation link to.")] ResendConfirmationDto resendConfirmationDto,
        ResendConfirmationHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(resendConfirmationDto.Email, ct));
}
