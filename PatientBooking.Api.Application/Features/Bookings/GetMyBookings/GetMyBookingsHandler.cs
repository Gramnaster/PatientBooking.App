using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.GetMyBookings;

public sealed class GetMyBookingsHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient
)
{
    public async Task<Outcome<IReadOnlyList<GetBookingDto>>> HandleAsync(CancellationToken ct)
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        List<GetBookingDto> bookings = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.PatientId == patient.Id && b.DeletedAtUtc == null)
            .OrderByDescending(b => b.AppointmentStartUtc)
            .ProjectToGetBookingDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetBookingDto>>(bookings);
    }
}
