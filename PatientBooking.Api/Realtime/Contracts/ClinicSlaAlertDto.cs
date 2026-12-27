using System.Diagnostics.CodeAnalysis;
using MessagePack;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record ClinicSlaAlertDto(
    [property: Key(0)] int ClinicId,
    [property: Key(1)] double AverageWaitSeconds,
    [property: Key(2)] double ThresholdSeconds,
    [property: Key(3)] int WaitSampleCount,
    [property: Key(4)] DateTimeOffset WindowStartUtc,
    [property: Key(5)] DateTimeOffset WindowEndUtc
);
