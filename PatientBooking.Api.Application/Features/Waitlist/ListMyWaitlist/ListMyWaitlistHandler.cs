using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.ListMyWaitlist;

public sealed class ListMyWaitlistHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    TimeProvider clock
)
{
    public async Task<Outcome<IReadOnlyList<WaitlistEntryDto>>> HandleAsync(CancellationToken ct)
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        List<WaitlistEntryDto> entries = await patientBookingDbContext
            .WaitlistEntries
            .AsNoTracking()
            .Where(e => e.PatientId == patient.Id)
            .WhereActive(clock.GetUtcNow())
            .OrderBy(e => e.PreferredDateUtc)
            .ThenBy(e => e.Id)
            .ProjectToWaitlistEntryDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<WaitlistEntryDto>>(entries);
    }
}
