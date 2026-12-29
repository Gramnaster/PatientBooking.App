using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorLogin;

// Second login step: a valid pending token plus a TOTP or recovery code yields a full token pair.
public sealed class TwoFactorLoginHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    TokenIssuer tokenIssuer,
    ILogger<TwoFactorLoginHandler> logger
)
{
    public async Task<Outcome<LoginResponseDto>> HandleAsync(string pendingToken, string code, CancellationToken ct)
    {
        var ipAddress = currentUser.IpAddress ?? "unknown";

        var pending = await tokenIssuer.ValidatePendingTokenAsync(pendingToken, ct);
        if (pending is null)
        {
            return AuthErrors.TwoFactorSessionExpired;
        }

        var (userId, stampHash) = pending.Value;
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return AuthErrors.TwoFactorSessionUserMissing;
        }

        if (!TokenIssuer.MatchesStamp(user, stampHash))
        {
            return AuthErrors.TwoFactorSessionExpired;
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            return AuthErrors.AccountLocked;
        }

        var isTotpValid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            TokenOptions.DefaultAuthenticatorProvider,
            code
        );
        var isValid = isTotpValid ||
            await userManager.RedeemTwoFactorRecoveryCodeAsync(user, code) is { Succeeded: true };
        if (!isValid)
        {
            logger.InvalidTwoFactorCode(userId);
            await userManager.AccessFailedAsync(user);
            return AuthErrors.InvalidTwoFactorCode;
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct);
    }
}
