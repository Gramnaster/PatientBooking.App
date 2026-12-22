using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Identity;

// Shared by token validation and the hub, so both agree on who may still connect.
internal static class ActiveAccount
{
    public static IQueryable<ApplicationUser> Query(PatientBookingDbContext db, string userId, DateTimeOffset now) =>
        db
            .Users
            .AsNoTracking()
            .Where(
                user => user.Id == userId && user.DeletedAtUtc == null &&
                    (user.LockoutEnd == null || user.LockoutEnd <= now)
            );
}
