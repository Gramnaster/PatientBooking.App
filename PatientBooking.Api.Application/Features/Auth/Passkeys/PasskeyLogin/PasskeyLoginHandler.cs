using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLogin;

// Passkey sign-in. Every failure is auth.invalid-credentials, so a response never reveals whether the credential,
// the challenge, or the account state was the problem. A verified passkey (user verification required) is the full
// factor, so an account with 2FA enabled still gets tokens directly instead of a pending-token challenge.
public sealed class PasskeyLoginHandler(
    UserManager<ApplicationUser> userManager,
    IPasskeyCeremony ceremony,
    IPasskeyChallengeStore challengeStore,
    ICurrentUser currentUser,
    TokenIssuer tokenIssuer,
    ILogger<PasskeyLoginHandler> logger
)
{
    public async Task<Outcome<LoginResponseDto>> HandleAsync(PasskeyLoginDto dto, CancellationToken ct)
    {
        var lookup = await challengeStore.ConsumeAsync(PasskeyChallengePurpose.Login, dto.ChallengeToken, ct);
        if (lookup.Status == PasskeyChallengeStatus.Unavailable)
        {
            logger.PasskeyStoreUnavailable();
            return AuthErrors.PasskeysUnavailable;
        }

        if (lookup.Challenge is null)
        {
            return Reject("challenge-invalid");
        }

        var verification = await ceremony.VerifyLoginAsync(dto.Credential, lookup.Challenge.State, ct);
        if (verification is null)
        {
            logger.PasskeyVerificationFailed("assertion", "assertion-invalid");
            return Reject("assertion-invalid");
        }

        // A failed assertion deliberately does not increment AccessFailed: a signature cannot be guessed, and it would let anyone lock a victim out.
        var user = verification.User;
        if (user.DeletedAtUtc is not null)
        {
            return Reject("account-deleted");
        }

        if (!await userManager.IsEmailConfirmedAsync(user))
        {
            return Reject("email-not-confirmed");
        }

        if (await userManager.IsLockedOutAsync(user))
        {
            return Reject("account-locked");
        }

        // Persists the new signature counter; a failed write fails the sign-in so a cloned authenticator stays detectable.
        IdentityResult updateResult = await userManager.AddOrUpdatePasskeyAsync(user, verification.Passkey);
        if (!updateResult.Succeeded)
        {
            return Reject("counter-update-failed");
        }

        IdentityResult resetResult = await userManager.ResetAccessFailedCountAsync(user);
        if (!resetResult.Succeeded)
        {
            return Reject("lockout-reset-failed");
        }

        var ipAddress = currentUser.IpAddress ?? "unknown";
        return new Success<LoginResponseDto>(await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct));
    }

    private UnauthorizedError Reject(string reason)
    {
        logger.PasskeyLoginRejected(reason);
        return AuthErrors.InvalidCredentials;
    }
}
