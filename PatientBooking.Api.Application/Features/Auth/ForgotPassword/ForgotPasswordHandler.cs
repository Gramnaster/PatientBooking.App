using System.Buffers.Text;
using System.Text;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ForgotPassword;

// Always succeeds, so the response never reveals whether the email has an account.
public sealed class ForgotPasswordHandler(
    UserManager<ApplicationUser> userManager,
    ICurrentUser currentUser,
    IAccountEmailSender emailSender
)
{
    public async Task<Outcome> HandleAsync(string email, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is not null)
        {
            await SendPasswordResetEmailAsync(user);
        }

        return Success.Instance;
    }

    private async Task SendPasswordResetEmailAsync(ApplicationUser user)
    {
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var encodedToken = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token));

        var resetLink =
            $"{currentUser.Origin}/api/auth/reset-password?userId={Uri.EscapeDataString(user.Id)}&token={Uri.EscapeDataString(encodedToken)}";

        await emailSender.SendPasswordResetLinkAsync(user, user.Email!, resetLink);
    }
}
