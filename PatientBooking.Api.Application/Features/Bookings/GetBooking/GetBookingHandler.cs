using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.GetBooking;

public sealed class GetBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient
)
{
    public async Task<Outcome<GetBookingDto>> HandleAsync(int id, CancellationToken ct)
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        // Missing and not-owned both return NotFound. Caller can't tell which.
        GetBookingDto? booking = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == id && b.PatientId == patient.Id && b.DeletedAtUtc == null)
            .ProjectToGetBookingDto()
            .FirstOrDefaultAsync(ct);

        if (booking is null)
        {
            return BookingErrors.NotFound(id);
        }

        return new Success<GetBookingDto>(booking);
    }
}
