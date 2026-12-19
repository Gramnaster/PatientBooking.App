using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class ExternalLoginEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/external", HandleAsync)
            .WithName("ExternalLogin")
            .WithSummary("Signs in with a Google ID token.")
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<LoginResponseDto>, ProblemHttpResult>> HandleAsync(
        [FromBody] ExternalLoginDto externalLoginDto,
        ExternalLoginHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(externalLoginDto, ct));
}
