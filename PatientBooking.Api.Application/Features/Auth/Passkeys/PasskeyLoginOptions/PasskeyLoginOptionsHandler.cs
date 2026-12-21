using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLoginOptions;

// Usernameless: no account is named, so this route cannot be used to probe which emails exist.
public sealed class PasskeyLoginOptionsHandler(
    IPasskeyCeremony ceremony,
    IPasskeyChallengeStore challengeStore,
    ILogger<PasskeyLoginOptionsHandler> logger
)
{
    public async Task<Outcome<PasskeyChallengeResponseDto>> HandleAsync(CancellationToken ct)
    {
        var options = await ceremony.CreateLoginOptionsAsync(ct);

        var token = await challengeStore.StoreAsync(PasskeyChallengePurpose.Login, userId: null, options.State, ct);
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
