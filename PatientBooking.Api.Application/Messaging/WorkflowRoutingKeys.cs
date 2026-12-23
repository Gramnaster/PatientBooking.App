namespace PatientBooking.Api.Application.Messaging;

public static class WorkflowRoutingKeys
{
    public const string SlotOpened = "waitlist.slot-opened";

    // Enters the delay queue, which hands the message on as OfferExpired once the offer window has passed.
    public const string OfferMade = "waitlist.offer-made";
    public const string OfferExpired = "waitlist.offer-expired";
}
