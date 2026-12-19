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
            .WithTags("Auth")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });

        endpoints
            .MapDelete("/api/Auth/users/{userId}/permanent", HardDeleteAsync)
            .WithName("DeleteUserPermanently")
            .WithSummary("Permanently deletes a user account (Admin).")
            .WithTags("Auth")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SoftDeleteAsync(
        string userId,
        DeleteUserHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.SoftDeleteAsync(userId, ct));

    private static async Task<Results<NoContent, ProblemHttpResult>> HardDeleteAsync(
        string userId,
        DeleteUserHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HardDeleteAsync(userId, ct));
}
