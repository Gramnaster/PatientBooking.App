using System.Diagnostics.CodeAnalysis;
using MessagePack;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record ClinicBoardSnapshotDto(
    [property: Key(0)] int ClinicId,
    [property: Key(1)] DateOnly Date,
    [property: Key(2)] TimeOnly? OpenTime,
    [property: Key(3)] TimeOnly? CloseTime,
    [property: Key(4)] IReadOnlyList<ClinicBoardSlotSnapshotDto> Slots
);
