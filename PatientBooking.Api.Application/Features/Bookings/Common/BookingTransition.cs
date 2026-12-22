using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// The load, apply, save, publish sequence shared by the four clinic staff transitions.
public sealed class BookingTransition(
    IPatientBookingDbContext patientBookingDbContext,
    BookingRealtimePublisher publisher,
    TimeProvider clock
)
{
    public async Task<Outcome<BookingLifecycleDto>> ApplyAsync(
        int clinicId,
        int bookingId,
        Func<Booking, DateTimeOffset, Outcome> apply,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(apply);

        // Scoped to the clinic in the route, so another clinic's booking reads as not found.
        var match = await patientBookingDbContext
            .Bookings
            .Where(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .Select(b => new { Booking = b, PatientUserId = b.Patient!.UserId })
            .FirstOrDefaultAsync(ct);

        if (match is null)
        {
            return BookingErrors.NotFound(bookingId);
        }

        Booking booking = match.Booking;
        Outcome applied = apply(booking, clock.GetUtcNow());
        if (applied.Value is AppError error)
        {
            return error;
        }

        await patientBookingDbContext.SaveChangesAsync(ct);
        await publisher.PublishAsync(
            new BookingStateChangedNotification(
                booking.ClinicId,
                booking.AppointmentDateUtc,
                booking.Id,
                booking.BookingNumber,
                booking.Status,
                match.PatientUserId
            )
        );

        return new Success<BookingLifecycleDto>(
            new BookingLifecycleDto(
                booking.Id,
                booking.ClinicId,
                booking.BookingNumber,
                booking.Status,
                booking.AppointmentStartUtc,
                booking.AppointmentEndUtc,
                booking.CheckedInAtUtc,
                booking.ConsultationStartedAtUtc,
                booking.CompletedAtUtc
            )
        );
    }
}
