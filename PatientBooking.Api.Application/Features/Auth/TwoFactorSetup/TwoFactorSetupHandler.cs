using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;

// Creates the Authenticator URI for compatibility with existing products
public sealed class TwoFactorSetupHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IOptions<JwtSettings> jwtOptions
)
{
    public async Task<Outcome<TwoFactorSetupDto>> HandleAsync(CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        // The key is the second factor, so a Bearer token alone must not read it back.
        if (user.TwoFactorEnabled)
        {
            return AuthErrors.TwoFactorAlreadyEnabled;
        }

        var unformattedKey = await userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(unformattedKey))
        {
            await userManager.ResetAuthenticatorKeyAsync(user);
            unformattedKey = await userManager.GetAuthenticatorKeyAsync(user);
        }

        TwoFactorSetupDto twoFactorSetupDto = new()
        {
            SharedKey = unformattedKey!,
            AuthenticatorUri = BuildAuthenticatorUri(user, unformattedKey!, jwtOptions.Value.Issuer),
        };
        return new Success<TwoFactorSetupDto>(twoFactorSetupDto);
    }

    // Mirrors Identity UI's own EnableAuthenticator page format, which is what every authenticator app
    // (Google, Authy, etc.) expects to scan as a QR code.
    private static string BuildAuthenticatorUri(ApplicationUser user, string unformattedKey, string issuer) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(user.Email!)}" +
            $"?secret={unformattedKey}&issuer={Uri.EscapeDataString(issuer)}&digits=6";
}
