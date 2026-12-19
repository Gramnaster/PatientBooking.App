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
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody] ForgotPasswordDto forgotPasswordDto,
        ForgotPasswordHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(forgotPasswordDto.Email, ct));
}
