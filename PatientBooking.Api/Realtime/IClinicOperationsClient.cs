using System.Diagnostics.CodeAnalysis;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Api.Realtime;

// Method names are the wire names clients subscribe to.
[SuppressMessage("Maintainability", "CA1515", Justification = "SignalR's generated typed-client proxy cannot implement an internal interface.")]
public interface IClinicOperationsClient
{
    Task BookingStateChanged(BookingStateChangedEvent message);

    Task QueuePositionUpdated(QueuePositionUpdatedEvent message);

    Task ClinicBoardUpdated(ClinicBoardUpdatedEvent message);

    Task WaitlistOfferReceived(WaitlistOfferReceivedEvent message);

    Task ClinicKpiTick(ClinicKpiTickDto message);

    Task ClinicSlaAlert(ClinicSlaAlertDto message);
}
