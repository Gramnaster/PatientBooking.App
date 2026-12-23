using System.Diagnostics.CodeAnalysis;
using MessagePack;

namespace PatientBooking.Api.Realtime.Contracts;

[SuppressMessage("Maintainability", "CA1515", Justification = "MessagePack only builds formatters for public types.")]
[MessagePackObject]
public sealed record WaitlistOfferReceivedEvent(
    [property: Key(0)] int WaitlistEntryId,
    [property: Key(1)] int ClinicId,
    [property: Key(2)] DateTimeOffset SlotStartUtc,
    [property: Key(3)] DateTimeOffset SlotEndUtc,
    [property: Key(4)] DateTimeOffset OfferExpiresAtUtc
);
