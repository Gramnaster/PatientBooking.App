using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Soft and hard deletion shared by the self-service and admin slices, plus the last-admin guard.
public sealed class AccountDeletion(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    RefreshTokenRevoker refreshTokenRevoker,
    IUserConnectionRevoker connectionRevoker,
    TimeProvider clock
)
{
    public async Task<AppError?> BlockIfLastAdminAsync(ApplicationUser user, CancellationToken ct)
    {
        bool isAdmin = await patientBookingDbContext.Admins.AnyAsync(a => a.UserId == user.Id, ct);
        if (!isAdmin)
        {
            return null;
        }

        var anotherAdminExists = await patientBookingDbContext.Admins.AnyAsync(a => a.UserId != user.Id, ct);
        return anotherAdminExists ? null : AuthErrors.LastAdmin;
    }

    public async Task<Outcome> SoftDeleteAsync(ApplicationUser user, CancellationToken ct)
    {
        if (user.DeletedAtUtc is not null)
            return Success.Instance;

        user.UpdatedAtUtc = clock.GetUtcNow();
        user.DeletedAtUtc = clock.GetUtcNow();
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;

        // One transaction, so a failure never leaves a deleted account with a live session or an old stamp.
        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        IdentityResult updateResult = await userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(updateResult.Errors);
        }

        IdentityResult stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(stampResult.Errors);
        }

        // A client disconnect must not cancel a mandatory revocation.
        await refreshTokenRevoker.RevokeAllActiveAsync(user.Id, CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        // The deletion is committed, so the request token must not skip this.
        await connectionRevoker.RevokeUserConnectionsAsync(user.Id, CancellationToken.None);
        return Success.Instance;
    }

    public async Task<Outcome> HardDeleteAsync(ApplicationUser user, CancellationToken ct)
    {
        IdentityResult deleteResult = await userManager.DeleteAsync(user);
        if (!deleteResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(deleteResult.Errors);
        }

        await connectionRevoker.RevokeUserConnectionsAsync(user.Id, CancellationToken.None);
        return Success.Instance;
    }
}
