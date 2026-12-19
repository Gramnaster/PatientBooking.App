using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.DeleteUser;

// Admin path, by target userId - no password re-auth here (an admin can't know a target's
// password). Role membership, checked by [Authorize(Roles = "Admin")] at the controller, is
// the gate instead. Success is logged as a security-relevant audit event.
public sealed class DeleteUserHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    AccountDeletion accountDeletion,
    ILogger<DeleteUserHandler> logger
)
{
    public async Task<Outcome> SoftDeleteAsync(string userId, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        var lastAdminError = await accountDeletion.BlockIfLastAdminAsync(user, ct);
        if (lastAdminError is not null)
        {
            return lastAdminError;
        }

        var result = await accountDeletion.SoftDeleteAsync(user, ct);
        if (result.Value is Success)
        {
            logger.AccountSoftDeletedByAdmin(currentUser.UserId, userId);
        }

        return result;
    }

    public async Task<Outcome> HardDeleteAsync(string userId, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        var lastAdminError = await accountDeletion.BlockIfLastAdminAsync(user, ct);
        if (lastAdminError is not null)
        {
            return lastAdminError;
        }

        var result = await accountDeletion.HardDeleteAsync(user, ct);
        if (result.Value is Success)
        {
            logger.AccountHardDeletedByAdmin(currentUser.UserId, userId);
        }

        return result;
    }
}
