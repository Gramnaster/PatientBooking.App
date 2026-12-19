using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;

// Resets auth key too - re-enabling later requires a fresh QR scan
// Matches Identity UI's own disable behaviour, rather than silently letting stale key work again
public sealed class TwoFactorDisableHandler(UserManager<ApplicationUser> userManager, ICurrentUser currentUser)
{
    public async Task<Outcome> HandleAsync(CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        await userManager.SetTwoFactorEnabledAsync(user, enabled: false);
        await userManager.ResetAuthenticatorKeyAsync(user);

        return Success.Instance;
    }
}
