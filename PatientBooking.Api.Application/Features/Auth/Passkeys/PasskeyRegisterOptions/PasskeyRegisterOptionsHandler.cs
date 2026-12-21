using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyRegisterOptions;

// Starts a registration ceremony for the authenticated caller; the challenge is bound to their user id.
public sealed class PasskeyRegisterOptionsHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IPasswordSignInChecker passwordSignInChecker,
    IPasskeyCeremony ceremony,
    IPasskeyChallengeStore challengeStore,
    ILogger<PasskeyRegisterOptionsHandler> logger
)
{
    public async Task<Outcome<PasskeyChallengeResponseDto>> HandleAsync(
        PasskeyRegisterOptionsDto? dto,
        CancellationToken ct
    )
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        // Step-up: a Bearer token alone must not enroll a credential that bypasses TOTP. No password means no step-up, so fail closed.
        if (!await userManager.HasPasswordAsync(user))
        {
            logger.PasskeyRegistrationRejected("no-password");
            return AuthErrors.PasswordConfirmationRequired;
        }

        var signInResult = await passwordSignInChecker.CheckPasswordSignInAsync(
            user,
            dto?.CurrentPassword ?? string.Empty,
            lockoutOnFailure: true
        );
        if (!signInResult.Succeeded)
        {
            logger.PasskeyRegistrationRejected("step-up-failed");
            return AuthErrors.InvalidCredentials;
        }

        var accountName = user.UserName ?? user.Id;
        var options = await ceremony.CreateRegistrationOptionsAsync(user.Id, accountName, accountName, ct);

        var token = await challengeStore.StoreAsync(PasskeyChallengePurpose.Registration, user.Id, options.State, ct);
        if (token is null)
        {
            logger.PasskeyStoreUnavailable();
            return AuthErrors.PasskeysUnavailable;
        }

        return new Success<PasskeyChallengeResponseDto>(new PasskeyChallengeResponseDto
        {
            ChallengeToken = token,
            Options = options.OptionsJson
        });
    }
}
