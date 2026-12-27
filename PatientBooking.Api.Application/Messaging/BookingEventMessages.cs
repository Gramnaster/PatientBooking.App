using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Messaging;

// Builds the outbox row for a booking state change. Callers add it in the transaction that makes it true.
public static class BookingEventMessages
{
    private const int SchemaVersion = 1;

    // Expects the booking after the change, with its id assigned.
    public static OutboxMessage Create(
        Booking booking,
        BookingStatus? statusFrom,
        decimal? feeTotal,
        DateTimeOffset occurredAtUtc
    )
    {
        ArgumentNullException.ThrowIfNull(booking);

        // PostgreSQL stores microseconds, so the event keeps the same instant as the booking column.
        DateTimeOffset recordedAtUtc = occurredAtUtc.AddTicks(-(occurredAtUtc.Ticks % TimeSpan.TicksPerMicrosecond));
        Guid eventId = Guid.CreateVersion7();
        string eventType = booking.Status switch
        {
            BookingStatus.Scheduled => BookingEventTypes.Created,
            BookingStatus.CheckedIn => BookingEventTypes.CheckedIn,
            BookingStatus.InConsultation => BookingEventTypes.ConsultationStarted,
            BookingStatus.Completed => BookingEventTypes.Completed,
            BookingStatus.Cancelled => BookingEventTypes.Cancelled,
            BookingStatus.NoShow => BookingEventTypes.NoShow,
            _ => throw new UnreachableException()
        };
        int? durationMinutes = booking.Status is BookingStatus.Scheduled or BookingStatus.Completed
            ? (int)(booking.AppointmentEndUtc - booking.AppointmentStartUtc).TotalMinutes
            : null;
        long? waitTimeSeconds = booking.Status == BookingStatus.InConsultation &&
            booking.ConsultationStartedAtUtc - booking.CheckedInAtUtc is { } wait
            ? Math.Max(0, (long)wait.TotalSeconds)
            : null;

        BookingEvent bookingEvent = new(
            eventId,
            eventType,
            SchemaVersion,
            recordedAtUtc,
            booking.ClinicId,
            booking.Id,
            booking.Status,
            statusFrom,
            durationMinutes,
            feeTotal,
            waitTimeSeconds
        );

        return new OutboxMessage
        {
            Id = eventId,
            Transport = OutboxTransport.Kafka,
            Destination = BookingEventTypes.Topic,
            MessageKey = booking.ClinicId.ToString(CultureInfo.InvariantCulture),
            EventType = eventType,
            SchemaVersion = SchemaVersion,
            Payload = JsonSerializer.Serialize(bookingEvent, BookingEventJsonContext.Default.BookingEvent),
            TraceParent = Activity.Current?.Id,
            CreatedAtUtc = recordedAtUtc,
        };
    }
}
