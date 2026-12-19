using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ResendConfirmation;

// Always succeeds, so the response never reveals whether the email belongs to an unconfirmed account.
public sealed class ResendConfirmationHandler(
    UserManager<ApplicationUser> userManager,
    ConfirmationLinkBuilder confirmationLinkBuilder,
    IAccountEmailSender emailSender
)
{
    public async Task<Outcome> HandleAsync(string email, CancellationToken ct)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is not null && !await userManager.IsEmailConfirmedAsync(user))
        {
            // Unchanged synchronous SMTP send; only registration goes through the outbox.
            var confirmationLink = await confirmationLinkBuilder.BuildAsync(user, ct);
            await emailSender.SendConfirmationLinkAsync(user, user.Email!, confirmationLink);
        }

        return Success.Instance;
    }
}
