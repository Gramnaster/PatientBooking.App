using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Tests.Infrastructure;

// Stands in for SMTP at the outside boundary so every password login does not open a mail connection.
internal sealed class NoOpLoginNotificationSender : ILoginNotificationSender
{
    public Task SendLoginNotificationAsync(
        ApplicationUser user,
        string ipAddress,
        DateTimeOffset occuredAtUtc,
        CancellationToken ct
    ) => Task.CompletedTask;
}
