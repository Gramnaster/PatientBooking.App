using System.Buffers.Text;
using System.Text;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ConfirmEmail;

public sealed class ConfirmEmailHandler(UserManager<ApplicationUser> userManager)
{
    public async Task<Outcome> HandleAsync(string userId, string token, CancellationToken ct)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return AuthErrors.UserNotFound;
        }

        string decodedToken;
        try
        {
            decodedToken = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token));
        }
        catch (FormatException)
        {
            return AuthErrors.InvalidConfirmationToken;
        }

        IdentityResult confirmResult = await userManager.ConfirmEmailAsync(user, decodedToken);
        return confirmResult.Succeeded ? Success.Instance : AuthErrors.IdentityRejected(confirmResult.Errors);
    }
}
