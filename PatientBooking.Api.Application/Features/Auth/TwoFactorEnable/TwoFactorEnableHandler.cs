using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;

public sealed class TwoFactorEnableHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    RefreshTokenRevoker refreshTokenRevoker,
    IPatientBookingDbContext patientBookingDbContext
)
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

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        // Codes first: null means the store rejected the update, and 2FA must not switch on without them.
        var recoveryCodes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);
        if (recoveryCodes is null)
        {
            return AuthErrors.IdentityRejected([]);
        }

        IdentityResult enableResult = await userManager.SetTwoFactorEnabledAsync(user, enabled: true);
        if (!enableResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(enableResult.Errors);
        }

        // Other sessions were opened without the second factor; the caller's access token lives until it expires.
        await refreshTokenRevoker.RevokeAllActiveAsync(user.Id, ct);
        await transaction.CommitAsync(ct);

        TwoFactorEnabledDto twoFactorEnabledDto = new() { RecoveryCodes = recoveryCodes };

        return new Success<TwoFactorEnabledDto>(twoFactorEnabledDto);
    }
}
