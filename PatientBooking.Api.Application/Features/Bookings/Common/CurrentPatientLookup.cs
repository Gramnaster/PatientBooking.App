using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// The caller's own live Patient profile; every patient self-service slice scopes by it.
public sealed class CurrentPatientLookup(IPatientBookingDbContext patientBookingDbContext, ICurrentUser currentUser)
{
    public Task<Patient?> FindAsync(CancellationToken ct)
    {
        return patientBookingDbContext
            .Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == currentUser.UserId && p.DeletedAtUtc == null, ct);
    }
}
