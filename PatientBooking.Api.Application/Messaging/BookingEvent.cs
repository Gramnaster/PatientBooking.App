using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Messaging;

// Leaves the system through Kafka, so it never carries a direct identifier. See docs/schemas/booking-events.
public sealed record BookingEvent(
    Guid EventId,
    string EventType,
    int SchemaVersion,
    DateTimeOffset OccurredAtUtc,
    int ClinicId,
    int BookingId,
    BookingStatus StatusTo,
    BookingStatus? StatusFrom = null,
    int? DurationMinutes = null,
    decimal? FeeTotal = null,
    long? WaitTimeSeconds = null
);
