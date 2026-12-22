using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CancelClinicBooking;

public sealed class CancelClinicBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    BookingRealtimePublisher publisher,
    TimeProvider clock
)
{
    public async Task<Outcome> HandleAsync(int clinicId, int bookingId, CancellationToken ct)
    {
        Booking? booking = await patientBookingDbContext
            .Bookings
            .Include(b => b.LineItems)
            .FirstOrDefaultAsync(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null, ct);

        if (booking is null)
        {
            return BookingErrors.NotFound(bookingId);
        }

        // Looked up before the save, so a failure here leaves the booking untouched.
        string patientUserId = await patientBookingDbContext
            .Patients
            .Where(p => p.Id == booking.PatientId)
            .Select(p => p.UserId)
            .FirstAsync(ct);

        // Same six-hour notice rule as the patient path - no staff override.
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
                    patientUserId
                )
            );
        }

        return cancelled;
    }
}
