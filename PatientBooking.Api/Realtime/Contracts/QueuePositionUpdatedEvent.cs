using System.Diagnostics.CodeAnalysis;
using MessagePack;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record QueuePositionUpdatedEvent(
    [property: Key(0)] int ClinicId,
    [property: Key(1)] DateOnly Date,
    [property: Key(2)] int BookingId,
    [property: Key(3)] int Position
);
