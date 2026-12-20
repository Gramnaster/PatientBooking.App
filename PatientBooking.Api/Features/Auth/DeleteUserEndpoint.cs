using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Auth.DeleteUser;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class DeleteUserEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Auth/users/{userId}", SoftDeleteAsync)
            .WithName("DeleteUser")
            .WithSummary("Soft-deletes a user account (Admin).")
            .WithDescription(
                "Deactivates the specified user account and revokes active sessions. Requires the Admin role. Returns 400 if identity rejects the update (auth.identity-rejected), 401 when unauthenticated, 403 without the Admin role, 404 when the user does not exist (auth.user-not-found), and 409 if the target is the last admin (auth.last-admin)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });

        endpoints
            .MapDelete("/api/Auth/users/{userId}/permanent", HardDeleteAsync)
            .WithName("DeleteUserPermanently")
            .WithSummary("Permanently deletes a user account (Admin).")
            .WithDescription(
                "Permanently removes the specified user account and associated data. Requires the Admin role. Returns 400 if identity rejects the deletion (auth.identity-rejected), 401 when unauthenticated, 403 without the Admin role, 404 when the user does not exist (auth.user-not-found), and 409 if the target is the last admin (auth.last-admin)."
            )
            .WithTags("Auth")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SoftDeleteAsync(
        [Description("Identifier of the user account to soft-delete.")] string userId,
        DeleteUserHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.SoftDeleteAsync(userId, ct));

    private static async Task<Results<NoContent, ProblemHttpResult>> HardDeleteAsync(
        [Description("Identifier of the user account to permanently delete.")] string userId,
        DeleteUserHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HardDeleteAsync(userId, ct));
}
