using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;

// Resets auth key too - re-enabling later requires a fresh QR scan
// Matches Identity UI's own disable behaviour, rather than silently letting stale key work again
public sealed class TwoFactorDisableHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    RefreshTokenRevoker refreshTokenRevoker,
    IPatientBookingDbContext patientBookingDbContext
)
{
    public async Task<Outcome> HandleAsync(CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);
        IdentityResult disableResult = await userManager.SetTwoFactorEnabledAsync(user, enabled: false);
        if (!disableResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(disableResult.Errors);
        }

        IdentityResult resetResult = await userManager.ResetAuthenticatorKeyAsync(user);
        if (!resetResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(resetResult.Errors);
        }

        // Sessions that proved the second factor must not outlive it; the caller's access token lives until it expires.
        await refreshTokenRevoker.RevokeAllActiveAsync(user.Id, ct);
        await transaction.CommitAsync(ct);

        return Success.Instance;
    }
}
