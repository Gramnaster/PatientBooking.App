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
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody] ResendConfirmationDto resendConfirmationDto,
        ResendConfirmationHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(resendConfirmationDto.Email, ct));
}
