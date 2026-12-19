using System.Buffers.Text;
using System.Text;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Email-confirmation link for both the queued registration email and the synchronous resend.
public sealed class ConfirmationLinkBuilder(UserManager<ApplicationUser> userManager, ICurrentUser currentUser)
{
    public async Task<string> BuildAsync(ApplicationUser user, CancellationToken ct)
    {
        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        var encodedToken = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token));

        return $"{currentUser.Origin}/api/auth/confirm-email?userId={Uri.EscapeDataString(user.Id)}&token={Uri.EscapeDataString(encodedToken)}";
    }
}
