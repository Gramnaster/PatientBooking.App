using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;

public sealed class TwoFactorEnableHandler(UserManager<ApplicationUser> userManager, ICurrentUser currentUser)
{
    private const int RecoveryCodeCount = 10;

    public async Task<Outcome<TwoFactorEnabledDto>> HandleAsync(TwoFactorCodeDto codeDto, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        var isCodeValid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            TokenOptions.DefaultAuthenticatorProvider,
            codeDto.Code
        );
        if (!isCodeValid)
        {
            return AuthErrors.InvalidAuthenticatorCode;
        }

        await userManager.SetTwoFactorEnabledAsync(user, enabled: true);
        var recoveryCodes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);

        TwoFactorEnabledDto twoFactorEnabledDto = new() { RecoveryCodes = recoveryCodes ?? [], };

        return new Success<TwoFactorEnabledDto>(twoFactorEnabledDto);
    }
}
