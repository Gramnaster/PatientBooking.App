using System.Diagnostics.CodeAnalysis;
using MessagePack;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record ClinicBoardSlotSnapshotDto(
    [property: Key(0)] int BookingId,
    [property: Key(1)] string BookingNumber,
    [property: Key(2)] BookingStatus Status,
    [property: Key(3)] DateTimeOffset AppointmentStartUtc,
    [property: Key(4)] DateTimeOffset AppointmentEndUtc,
    [property: Key(5)] DateTimeOffset? CheckedInAtUtc,
    [property: Key(6)] DateTimeOffset? ConsultationStartedAtUtc,
    [property: Key(7)] DateTimeOffset? CompletedAtUtc,
    [property: Key(8)] int? QueuePosition
);
