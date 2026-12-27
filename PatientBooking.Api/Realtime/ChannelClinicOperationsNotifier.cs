using System.Diagnostics.CodeAnalysis;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Api.Realtime;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class ChannelClinicOperationsNotifier(
    RealtimeDispatchQueue queue,
    ClinicBoardInvalidationBus bus,
    ValkeyRealtimeBackplaneChannel backplane
) : IClinicOperationsNotifier
{
    public void PublishBookingStateChanged(BookingStateChangedNotification notification) =>
        queue.Enqueue(new RealtimeDispatchItem(StateChanged: notification));

    public void PublishQueuePositionsUpdated(IReadOnlyList<QueuePositionNotification> positions)
    {
        if (positions.Count > 0)
        {
            queue.Enqueue(new RealtimeDispatchItem(QueuePositions: [.. positions]));
        }
    }

    public void PublishWaitlistOffer(WaitlistOfferNotification notification) =>
        queue.Enqueue(new RealtimeDispatchItem(WaitlistOffer: notification));

    public void PublishClinicKpiTick(ClinicKpiTickNotification notification) =>
        queue.Enqueue(new RealtimeDispatchItem(KpiTick: notification));

    public void PublishClinicSlaAlert(ClinicSlaAlertNotification notification) =>
        queue.Enqueue(new RealtimeDispatchItem(SlaAlert: notification));

    // Streams are invalidated here, ahead of the queue, so a dropped item cannot leave a board stale.
    public void PublishClinicBoardDirty(int clinicId, DateOnly boardDate)
    {
        bus.Signal(clinicId, boardDate);
        backplane.PublishBoardDirty(clinicId, boardDate);
        queue.Enqueue(new RealtimeDispatchItem(BoardUpdated: new ClinicBoardUpdatedEvent(clinicId, boardDate)));
    }
}
