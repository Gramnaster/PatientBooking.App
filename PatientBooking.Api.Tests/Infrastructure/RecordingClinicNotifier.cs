using System.Collections.Concurrent;
using PatientBooking.Api.Application.Abstractions.Realtime;

namespace PatientBooking.Api.Tests.Infrastructure;

// Stands in for the SignalR side of the Kafka workers. OnTick and OnAlert can throw to stop a worker before its offset commit.
public sealed class RecordingClinicNotifier : IClinicOperationsNotifier
{
    private readonly ConcurrentQueue<ClinicKpiTickNotification> ticks = new();
    private readonly ConcurrentQueue<ClinicSlaAlertNotification> alerts = new();

    public IReadOnlyCollection<ClinicKpiTickNotification> Ticks => ticks;

    public IReadOnlyCollection<ClinicSlaAlertNotification> Alerts => alerts;

    public Action<ClinicKpiTickNotification>? OnTick { get; set; }

    public Action<ClinicSlaAlertNotification>? OnAlert { get; set; }

    public void PublishClinicKpiTick(ClinicKpiTickNotification notification)
    {
        ticks.Enqueue(notification);
        OnTick?.Invoke(notification);
    }

    public void PublishClinicSlaAlert(ClinicSlaAlertNotification notification)
    {
        alerts.Enqueue(notification);
        OnAlert?.Invoke(notification);
    }

    public void PublishBookingStateChanged(BookingStateChangedNotification notification) =>
        throw new NotSupportedException();

    public void PublishQueuePositionsUpdated(IReadOnlyList<QueuePositionNotification> positions) =>
        throw new NotSupportedException();

    public void PublishClinicBoardDirty(int clinicId, DateOnly boardDate) => throw new NotSupportedException();

    public void PublishWaitlistOffer(WaitlistOfferNotification notification) => throw new NotSupportedException();
}
