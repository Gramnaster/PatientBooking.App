using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// The load, apply, save, publish sequence shared by the four clinic staff transitions.
public sealed class BookingTransition(
    IPatientBookingDbContext patientBookingDbContext,
    BookingRealtimePublisher publisher,
    IOutboxWakeUp outboxWakeUp,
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
        BookingStatus statusFrom = booking.Status;
        DateTimeOffset now = clock.GetUtcNow();
        Outcome applied = apply(booking, now);
        if (applied.Value is AppError error)
        {
            return error;
        }

        // Line items are not loaded here, and only the completion event carries a fee.
        decimal? feeTotal = booking.Status == BookingStatus.Completed
            ? await patientBookingDbContext
                .Bookings
                .Where(b => b.Id == booking.Id)
                .Select(b => b.LineItems.Sum(l => l.Price))
                .FirstAsync(ct)
            : null;

        await patientBookingDbContext.OutboxMessages.AddAsync(
            BookingEventMessages.Create(booking, statusFrom, feeTotal, now),
            ct
        );
        await patientBookingDbContext.SaveChangesAsync(ct);

        outboxWakeUp.NotifyKafka();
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
