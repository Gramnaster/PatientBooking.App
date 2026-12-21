using System.Buffers.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.DeletePasskey;

// The lookup is scoped to the caller, so another user's or an unknown credential id 404s the same way.
public sealed class DeletePasskeyHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    ILogger<DeletePasskeyHandler> logger
)
{
    // A credential id is at most 1023 bytes, about 1364 base64url characters.
    private const int MaximumCredentialIdLength = 1400;

    public async Task<Outcome> HandleAsync(string credentialId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (
            string.IsNullOrEmpty(credentialId) || credentialId.Length > MaximumCredentialIdLength ||
            !Base64Url.IsValid(credentialId)
        )
        {
            return AuthErrors.PasskeyNotFound;
        }

        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        var credentialIdBytes = Base64Url.DecodeFromChars(credentialId);
        var passkey = await userManager.GetPasskeyAsync(user, credentialIdBytes);
        if (passkey is null)
        {
            return AuthErrors.PasskeyNotFound;
        }

        IdentityResult result = await userManager.RemovePasskeyAsync(user, credentialIdBytes);
        if (!result.Succeeded)
        {
            return AuthErrors.IdentityRejected(result.Errors);
        }

        logger.PasskeyRemoved(user.Id);
        return Success.Instance;
    }
}
