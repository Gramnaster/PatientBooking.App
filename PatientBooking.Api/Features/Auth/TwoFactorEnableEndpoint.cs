using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class TwoFactorEnableEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/2fa/enable", HandleAsync)
            .WithName("TwoFactorEnable")
            .WithSummary("Enables two-factor sign-in after verifying an authenticator code.")
            .WithTags("Auth")
            .RequireAuthorization();
    }

    private static async Task<Results<Ok<TwoFactorEnabledDto>, ProblemHttpResult>> HandleAsync(
        [FromBody] TwoFactorCodeDto codeDto,
        TwoFactorEnableHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(codeDto, ct));
}
