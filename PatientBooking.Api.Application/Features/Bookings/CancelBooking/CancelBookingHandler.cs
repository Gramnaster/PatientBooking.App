using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CancelBooking;

public sealed class CancelBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    BookingCancellation cancellation
)
{
    public async Task<Outcome> HandleAsync(int id, CancellationToken ct)
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        Booking? booking = await patientBookingDbContext
            .Bookings
            .Include(b => b.LineItems)
            .FirstOrDefaultAsync(b => b.Id == id && b.PatientId == patient.Id && b.DeletedAtUtc == null, ct);

        return booking is null ? BookingErrors.NotFound(id) : await cancellation.CancelAsync(booking, ct);
    }
}
