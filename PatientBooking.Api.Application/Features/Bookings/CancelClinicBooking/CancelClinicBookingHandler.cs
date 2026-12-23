using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CancelClinicBooking;

public sealed class CancelClinicBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    BookingCancellation cancellation
)
{
    public async Task<Outcome> HandleAsync(int clinicId, int bookingId, CancellationToken ct)
    {
        Booking? booking = await patientBookingDbContext
            .Bookings
            .Include(b => b.LineItems)
            .FirstOrDefaultAsync(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null, ct);

        return booking is null ? BookingErrors.NotFound(bookingId) : await cancellation.CancelAsync(booking, ct);
    }
}
