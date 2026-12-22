using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CancelBooking;

public sealed class CancelBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    BookingRealtimePublisher publisher,
    TimeProvider clock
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

        if (booking is null)
        {
            return BookingErrors.NotFound(id);
        }

        // The booking enforces the 6-hour notice rule; only a successful cancel is saved.
        Outcome cancelled = booking.Cancel(clock.GetUtcNow());
        if (cancelled.Value is Success)
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
            await publisher.PublishAsync(
                new BookingStateChangedNotification(
                    booking.ClinicId,
                    booking.AppointmentDateUtc,
                    booking.Id,
                    booking.BookingNumber,
                    booking.Status,
                    patient.UserId
                )
            );
        }

        return cancelled;
    }
}
