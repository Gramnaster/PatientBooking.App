using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.DeleteAccount;

// Caller deletes their own account; a password account must re-confirm its password first.
public sealed class DeleteAccountHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    AccountDeletion accountDeletion
)
{
    public async Task<Outcome> SoftDeleteAsync(string? password, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null)
            return AuthErrors.UserNotFound;

        var passwordError = await ConfirmPasswordIfRequiredAsync(user, password);
        if (passwordError is not null)
            return passwordError;

        var lastAdminError = await accountDeletion.BlockIfLastAdminAsync(user, ct);
        return lastAdminError is not null ? lastAdminError : await accountDeletion.SoftDeleteAsync(user, ct);
    }

    public async Task<Outcome> HardDeleteAsync(string? password, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        var passwordError = await ConfirmPasswordIfRequiredAsync(user, password);
        if (passwordError is not null)
        {
            return passwordError;
        }

        var lastAdminError = await accountDeletion.BlockIfLastAdminAsync(user, ct);
        return lastAdminError is not null ? lastAdminError : await accountDeletion.HardDeleteAsync(user, ct);
    }

    private async Task<AppError?> ConfirmPasswordIfRequiredAsync(ApplicationUser user, string? password)
    {
        if (!await userManager.HasPasswordAsync(user))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            return AuthErrors.PasswordConfirmationRequired;
        }

        var passwordValid = await userManager.CheckPasswordAsync(user, password);
        return passwordValid ? null : AuthErrors.IncorrectPassword;
    }
}
