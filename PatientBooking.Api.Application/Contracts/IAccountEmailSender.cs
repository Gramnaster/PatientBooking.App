using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Contracts;

// Synchronous account emails UsersService sends; Identity's IEmailSender<T> lives only in the shared framework.
public interface IAccountEmailSender
{
    Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink);

    Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink);
}
