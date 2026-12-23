using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// Shared by the patient and staff cancel slices: the cancel, its email, and the freed slot commit together.
public sealed class BookingCancellation(
    IPatientBookingDbContext patientBookingDbContext,
    BookingRealtimePublisher publisher,
    IOutboxWakeUp outboxWakeUp,
    TimeProvider clock
)
{
    // Expects a tracked booking with its line items loaded.
    public async Task<Outcome> CancelAsync(Booking booking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(booking);

        DateTimeOffset now = clock.GetUtcNow();

        // The booking enforces the 6-hour notice rule for patients and staff alike.
        Outcome cancelled = booking.Cancel(now);
        if (cancelled.Value is not Success)
        {
            return cancelled;
        }

        var recipient = await patientBookingDbContext
            .Patients
            .Where(p => p.Id == booking.PatientId)
            .Select(
                p =>
                    new
                    {
                        p.UserId,
                        p.User!.Email,
                        p.User.FirstName,
                        p.User.LastName,
                        p.User.EmailConfirmed,
                        p.DeletedAtUtc,
                        UserDeletedAtUtc = p.User.DeletedAtUtc,
                    }
            )
            .FirstAsync(ct);

        // A closed or unverified account gets no mail carrying patient details.
        if (
            recipient is { DeletedAtUtc: null, UserDeletedAtUtc: null, EmailConfirmed: true } &&
            !string.IsNullOrWhiteSpace(recipient.Email)
        )
        {
            string clinicName = await patientBookingDbContext
                .Clinics
                .Where(c => c.Id == booking.ClinicId)
                .Select(c => c.Name)
                .FirstAsync(ct);
            await patientBookingDbContext.EmailOutboxMessages.AddAsync(
                CreateEmail(recipient.Email, $"{recipient.LastName}, {recipient.FirstName}", clinicName, booking, now),
                ct
            );
        }

        SlotOpened slot = new(booking.ClinicId, booking.AppointmentStartUtc, booking.AppointmentEndUtc);
        await patientBookingDbContext.OutboxMessages.AddAsync(WorkflowMessages.SlotOpened(slot, now), ct);
        await patientBookingDbContext.SaveChangesAsync(ct);

        outboxWakeUp.NotifyRabbitMq();
        await publisher.PublishAsync(
            new BookingStateChangedNotification(
                booking.ClinicId,
                booking.AppointmentDateUtc,
                booking.Id,
                booking.BookingNumber,
                booking.Status,
                recipient.UserId
            )
        );
        return cancelled;
    }

    private static EmailOutboxMessage CreateEmail(
        string email,
        string patientName,
        string clinicName,
        Booking booking,
        DateTimeOffset now
    )
    {
        string htmlBody = string.Create(
            CultureInfo.InvariantCulture,
            $"Hi {WebUtility.HtmlEncode(patientName)}, your booking {WebUtility.HtmlEncode(booking.BookingNumber)} at {WebUtility.HtmlEncode(clinicName)} for {booking.AppointmentStartUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC has been cancelled."
        );

        EmailEnvelope envelope = new(
            Guid.CreateVersion7(),
            email,
            $"Booking cancelled - {booking.BookingNumber}",
            htmlBody,
            PlainTextBody: null,
            now,
            ExpiresAtUtc: null,
            Kind: "BookingCancellation"
        );

        return new EmailOutboxMessage
        {
            Id = envelope.NotificationId,
            Recipient = email,
            Kind = envelope.Kind,
            Payload = JsonSerializer.Serialize(envelope),
            CreatedAtUtc = now,
        };
    }
}
