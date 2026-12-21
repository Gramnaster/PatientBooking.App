using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.RegisterPasskey;

// Finishes a registration ceremony. The challenge is consumed first (single use), then must be bound to the caller.
public sealed class RegisterPasskeyHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IPasskeyCeremony ceremony,
    IPasskeyChallengeStore challengeStore,
    ILogger<RegisterPasskeyHandler> logger
)
{
    public async Task<Outcome<PasskeySummaryDto>> HandleAsync(RegisterPasskeyDto dto, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        var lookup = await challengeStore.ConsumeAsync(PasskeyChallengePurpose.Registration, dto.ChallengeToken, ct);
        if (lookup.Status == PasskeyChallengeStatus.Unavailable)
        {
            logger.PasskeyStoreUnavailable();
            return AuthErrors.PasskeysUnavailable;
        }

        if (lookup.Challenge is null || !string.Equals(lookup.Challenge.UserId, user.Id, StringComparison.Ordinal))
        {
            logger.PasskeyRegistrationRejected("challenge-invalid");
            return AuthErrors.PasskeyRegistrationFailed;
        }

        var passkey = await ceremony.VerifyRegistrationAsync(dto.Credential, lookup.Challenge.State, user.Id, ct);
        if (passkey is null)
        {
            logger.PasskeyVerificationFailed("attestation", "attestation-invalid");
            logger.PasskeyRegistrationRejected("attestation-invalid");
            return AuthErrors.PasskeyRegistrationFailed;
        }

        // AddOrUpdatePasskeyAsync overwrites an existing credential id, so an existing one (same or another user) must be refused first.
        if (await userManager.FindByPasskeyIdAsync(passkey.CredentialId) is not null)
        {
            logger.PasskeyRegistrationRejected("credential-exists");
            return AuthErrors.PasskeyRegistrationFailed;
        }

        if (!string.IsNullOrWhiteSpace(dto.Name))
        {
            passkey.Name = dto.Name.Trim();
        }

        IdentityResult result = await userManager.AddOrUpdatePasskeyAsync(user, passkey);
        if (!result.Succeeded)
        {
            return AuthErrors.IdentityRejected(result.Errors);
        }

        logger.PasskeyRegistered(user.Id);
        return new Success<PasskeySummaryDto>(PasskeySummaryDtoFactory.From(passkey));
    }
}
