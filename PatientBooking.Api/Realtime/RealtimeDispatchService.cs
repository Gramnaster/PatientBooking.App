using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.SignalR;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Api.Realtime;

// Sends queued events to this instance's connections, and forwards local ones to the other instances.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class RealtimeDispatchService(
    RealtimeDispatchQueue queue,
    ValkeyRealtimeBackplaneChannel backplane,
    IHubContext<ClinicOperationsHub, IClinicOperationsClient> hub,
    ILogger<RealtimeDispatchService> logger
) : BackgroundService
{
    // A stalled socket holds the queue this long at most; the framework aborts that connection later.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (!item.IsRemote)
            {
                backplane.PublishDispatch(item);
            }

            await DeliverAsync(item, stoppingToken);
        }
    }

    private async Task DeliverAsync(RealtimeDispatchItem item, CancellationToken ct)
    {
        if (item.StateChanged is { } changed)
        {
            var message = new BookingStateChangedEvent(
                changed.ClinicId,
                changed.Date,
                changed.BookingId,
                changed.BookingNumber,
                changed.Status
            );
            await SendAsync(() => Staff(changed.ClinicId).BookingStateChanged(message), ct);
            await SendAsync(() => hub.Clients.User(changed.PatientUserId).BookingStateChanged(message), ct);
        }

        // Queue positions go to the patient's own connections only; staff refetch the board.
        foreach (var position in item.QueuePositions ?? [])
        {
            var message = new QueuePositionUpdatedEvent(
                position.ClinicId,
                position.Date,
                position.BookingId,
                position.Position
            );
            await SendAsync(() => hub.Clients.User(position.PatientUserId).QueuePositionUpdated(message), ct);
        }

        if (item.BoardUpdated is { } board)
        {
            await SendAsync(() => Staff(board.ClinicId).ClinicBoardUpdated(board), ct);
        }

        if (item.WaitlistOffer is { } offer)
        {
            var message = new WaitlistOfferReceivedEvent(
                offer.WaitlistEntryId,
                offer.ClinicId,
                offer.SlotStartUtc,
                offer.SlotEndUtc,
                offer.OfferExpiresAtUtc
            );
            await SendAsync(() => hub.Clients.User(offer.PatientUserId).WaitlistOfferReceived(message), ct);
        }

        if (item.KpiTick is { } tick)
        {
            var message = new ClinicKpiTickDto(
                tick.ClinicId,
                tick.DateUtc,
                tick.CreatedCount,
                tick.CheckedInCount,
                tick.CompletedCount,
                tick.CancelledCount,
                tick.NoShowCount,
                tick.WaitSampleCount == 0 ? null : (double)tick.TotalWaitSeconds / tick.WaitSampleCount,
                tick.ConfirmedRevenue,
                tick.UpdatedAtUtc
            );
            await SendAsync(() => Staff(tick.ClinicId).ClinicKpiTick(message), ct);
        }

        if (item.SlaAlert is { } alert)
        {
            var message = new ClinicSlaAlertDto(
                alert.ClinicId,
                alert.AverageWaitSeconds,
                alert.ThresholdSeconds,
                alert.WaitSampleCount,
                alert.WindowStartUtc,
                alert.WindowEndUtc
            );
            await SendAsync(() => hub.Clients.Group(HubGroups.Admins).ClinicSlaAlert(message), ct);
        }
    }

    // Each destination fails or times out alone, so the next one still gets its event.
    [SuppressMessage("Design", "CA1031", Justification = "One failed send must not stop later deliveries.")]
    private async Task SendAsync(Func<Task> send, CancellationToken ct)
    {
        try
        {
            await send().WaitAsync(SendTimeout, ct);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.LogDeliveryFailed(exception);
        }
    }

    private IClinicOperationsClient Staff(int clinicId) =>
        hub.Clients.Groups(HubGroups.Admins, HubGroups.Clinic(clinicId));
}
