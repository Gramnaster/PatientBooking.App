using System.Buffers.Text;
using System.Text;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ResetPassword;

// Caller has to present a real UserId + Token and you already need an email to attempt this
public sealed class ResetPasswordHandler(
    UserManager<ApplicationUser> userManager,
    RefreshTokenRevoker refreshTokenRevoker,
    IPatientBookingDbContext patientBookingDbContext
)
{
    public async Task<Outcome> HandleAsync(ResetPasswordDto resetPasswordDto, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(resetPasswordDto.UserId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        string decodedToken;
        try
        {
            decodedToken = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(resetPasswordDto.Token));
        }
        catch (FormatException)
        {
            return AuthErrors.InvalidResetToken;
        }

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);
        IdentityResult resetResult = await userManager.ResetPasswordAsync(
            user,
            decodedToken,
            resetPasswordDto.NewPassword
        );

        if (!resetResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(resetResult.Errors);
        }

        // A reset must end sessions an attacker may hold under the old password.
        await refreshTokenRevoker.RevokeAllActiveAsync(user.Id, ct);
        await transaction.CommitAsync(ct);
        return Success.Instance;
    }
}
