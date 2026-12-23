using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// Who a booking email goes to. A closed or unverified account gets no mail carrying patient details.
internal sealed record PatientMailRecipient(
    string UserId,
    string? Email,
    string FirstName,
    string LastName,
    bool EmailConfirmed,
    DateTimeOffset? PatientDeletedAtUtc,
    DateTimeOffset? UserDeletedAtUtc
)
{
    // Null when the account must not be mailed.
    public string? MailAddress =>
        EmailConfirmed && PatientDeletedAtUtc is null && UserDeletedAtUtc is null && !string.IsNullOrWhiteSpace(Email)
            ? Email
            : null;

    public static Task<PatientMailRecipient> FindAsync(
        IQueryable<Patient> patients,
        int patientId,
        CancellationToken ct
    ) =>
        patients
            .Where(p => p.Id == patientId)
            .Select(
                p => new PatientMailRecipient(
                    p.UserId,
                    p.User!.Email,
                    p.User.FirstName,
                    p.User.LastName,
                    p.User.EmailConfirmed,
                    p.DeletedAtUtc,
                    p.User.DeletedAtUtc
                )
            )
            .FirstAsync(ct);
}
