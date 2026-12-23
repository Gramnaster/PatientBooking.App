namespace PatientBooking.Api.Application.Abstractions.Realtime;

// Post-commit fan-out. Implementations only enqueue: they must never throw or block the HTTP write.
public interface IClinicOperationsNotifier
{
    void PublishBookingStateChanged(BookingStateChangedNotification notification);

    void PublishQueuePositionsUpdated(IReadOnlyList<QueuePositionNotification> positions);

    void PublishClinicBoardDirty(int clinicId, DateOnly boardDate);

    void PublishWaitlistOffer(WaitlistOfferNotification notification);
}
