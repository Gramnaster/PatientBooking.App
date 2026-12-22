using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Identity;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Realtime;

// What the database, not the token's claims, currently lets a connected user see.
internal sealed record ClinicHubAccess(bool IsAdmin, IReadOnlyList<int> ClinicIds)
{
    public bool CanView(int clinicId) => IsAdmin || ClinicIds.Contains(clinicId);

    // Null means the account is deleted, locked out, or gone.
    public static Task<ClinicHubAccess?> LoadAsync(
        PatientBookingDbContext db,
        string userId,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        ActiveAccount
            .Query(db, userId, now)
            .Select(
                user => new ClinicHubAccess(
                    db.Admins.Any(admin => admin.UserId == user.Id && admin.DeletedAtUtc == null),
                    db
                        .Employees
                        .Where(e => e.UserId == user.Id && e.DeletedAtUtc == null && e.ClinicId != null)
                        .Select(e => e.ClinicId!.Value)
                        .ToList()
                )
            )
            .FirstOrDefaultAsync(ct);
}
