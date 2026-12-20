using System.ComponentModel;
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
            .WithDescription(
                "Deactivates the authenticated caller's account and revokes active sessions after optional password confirmation. Returns 400 when password confirmation is required (auth.password-confirmation-required) or identity rejects the change (auth.identity-rejected), 401 when unauthenticated, 403 on incorrect password (auth.incorrect-password), 404 when the user does not exist (auth.user-not-found), and 409 if the caller is the last admin (auth.last-admin)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        endpoints
            .MapDelete("/api/Auth/account/permanent", HardDeleteAsync)
            .WithName("DeleteAccountPermanently")
            .WithSummary("Permanently deletes the caller's account after confirming the password.")
            .WithDescription(
                "Permanently removes the authenticated caller's account and associated data after optional password confirmation. Returns 400 when password confirmation is required (auth.password-confirmation-required) or identity rejects the change (auth.identity-rejected), 401 when unauthenticated, 403 on incorrect password (auth.incorrect-password), 404 when the user does not exist (auth.user-not-found), and 409 if the caller is the last admin (auth.last-admin)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SoftDeleteAsync(
        [FromBody][Description("Optional password confirmation for deactivating the caller's account.")] DeleteAccountDto deleteAccountDto,
        DeleteAccountHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.SoftDeleteAsync(deleteAccountDto.Password, ct));

    private static async Task<Results<NoContent, ProblemHttpResult>> HardDeleteAsync(
        [FromBody][Description("Optional password confirmation for permanently deleting the caller's account.")] DeleteAccountDto deleteAccount,
        DeleteAccountHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HardDeleteAsync(deleteAccount.Password, ct));
}
