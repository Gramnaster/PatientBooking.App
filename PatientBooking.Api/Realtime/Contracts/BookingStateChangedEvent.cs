using System.Diagnostics.CodeAnalysis;
using MessagePack;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record BookingStateChangedEvent(
    [property: Key(0)] int ClinicId,
    [property: Key(1)] DateOnly Date,
    [property: Key(2)] int BookingId,
    [property: Key(3)] string BookingNumber,
    [property: Key(4)] BookingStatus Status
);
