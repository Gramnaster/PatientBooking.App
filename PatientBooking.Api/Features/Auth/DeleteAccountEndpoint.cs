using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class DeleteAccountEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Auth/account", SoftDeleteAsync)
            .WithName("DeleteAccount")
            .WithSummary("Soft-deletes the caller's account after confirming the password.")
            .WithTags("Auth")
            .RequireAuthorization();

        endpoints
            .MapDelete("/api/Auth/account/permanent", HardDeleteAsync)
            .WithName("DeleteAccountPermanently")
            .WithSummary("Permanently deletes the caller's account after confirming the password.")
            .WithTags("Auth")
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SoftDeleteAsync(
        [FromBody] DeleteAccountDto deleteAccountDto,
        DeleteAccountHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.SoftDeleteAsync(deleteAccountDto.Password, ct));

    private static async Task<Results<NoContent, ProblemHttpResult>> HardDeleteAsync(
        [FromBody] DeleteAccountDto deleteAccount,
        DeleteAccountHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HardDeleteAsync(deleteAccount.Password, ct));
}
