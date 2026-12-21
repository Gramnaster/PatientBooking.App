using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.Passkeys.DeletePasskey;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class DeletePasskeyEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/auth/passkeys/{credentialId}", HandleAsync)
            .WithName("DeletePasskey")
            .WithSummary("Removes one of the caller's passkeys.")
            .WithDescription(
                "Removes the passkey with the given base64url credential id from the authenticated caller. Returns 401 when unauthenticated and 404 when the id is malformed, unknown, or belongs to another user (auth.passkey-not-found)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Base64url credential id of the passkey to remove.")] string credentialId,
        DeletePasskeyHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(credentialId, ct));
}
