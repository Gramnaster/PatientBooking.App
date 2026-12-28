using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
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
    IPasswordSignInChecker passwordSignInChecker,
    RefreshTokenRevoker refreshTokenRevoker,
    IPatientBookingDbContext patientBookingDbContext,
    ILogger<TwoFactorDisableHandler> logger
)
{
    public async Task<Outcome> HandleAsync(TwoFactorDisableDto dto, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        // Step-up: a Bearer token alone must not remove the second factor. No password means no step-up, so fail closed.
        if (!await userManager.HasPasswordAsync(user))
        {
            logger.TwoFactorDisableRejected("no-password");
            return AuthErrors.PasswordConfirmationRequired;
        }

        var signInResult = await passwordSignInChecker.CheckPasswordSignInAsync(
            user,
            dto.CurrentPassword,
            lockoutOnFailure: true
        );
        if (!signInResult.Succeeded)
        {
            logger.TwoFactorDisableRejected("step-up-failed");
            return AuthErrors.InvalidCredentials;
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
