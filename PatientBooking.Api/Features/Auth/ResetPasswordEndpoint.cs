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
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [FromBody] ResetPasswordDto resetPasswordDto,
        ResetPasswordHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(resetPasswordDto, ct));
}
