using System.Text.Json.Serialization;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Api.Realtime;

// Exactly one payload is set. Remote items came from another instance and are never published again.
internal sealed record RealtimeDispatchItem(
    BookingStateChangedNotification? StateChanged = null,
    IReadOnlyList<QueuePositionNotification>? QueuePositions = null,
    ClinicBoardUpdatedEvent? BoardUpdated = null,
    WaitlistOfferNotification? WaitlistOffer = null,
    ClinicKpiTickNotification? KpiTick = null,
    ClinicSlaAlertNotification? SlaAlert = null
)
{
    [JsonIgnore]
    public bool IsRemote { get; init; }
}
