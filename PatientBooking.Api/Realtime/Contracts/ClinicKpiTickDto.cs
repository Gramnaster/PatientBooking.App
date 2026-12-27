using System.Diagnostics.CodeAnalysis;
using MessagePack;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record ClinicKpiTickDto(
    [property: Key(0)] int ClinicId,
    [property: Key(1)] DateOnly Date,
    [property: Key(2)] int CreatedCount,
    [property: Key(3)] int CheckedInCount,
    [property: Key(4)] int CompletedCount,
    [property: Key(5)] int CancelledCount,
    [property: Key(6)] int NoShowCount,
    [property: Key(7)] double? AverageWaitSeconds,
    [property: Key(8)] decimal ConfirmedRevenue,
    [property: Key(9)] DateTimeOffset UpdatedAtUtc
);
