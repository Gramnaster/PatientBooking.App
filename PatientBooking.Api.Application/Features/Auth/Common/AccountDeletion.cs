using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Soft and hard deletion shared by the self-service and admin slices, plus the last-admin guard.
public sealed class AccountDeletion(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    RefreshTokenRevoker refreshTokenRevoker,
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

        IdentityResult updateResult = await userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(updateResult.Errors);
        }

        await userManager.UpdateSecurityStampAsync(user);
        await refreshTokenRevoker.RevokeAllActiveAsync(user.Id, ct);

        return Success.Instance;
    }

    public async Task<Outcome> HardDeleteAsync(ApplicationUser user, CancellationToken ct)
    {
        IdentityResult deleteResult = await userManager.DeleteAsync(user);
        return deleteResult.Succeeded ? Success.Instance : AuthErrors.IdentityRejected(deleteResult.Errors);
    }
}
