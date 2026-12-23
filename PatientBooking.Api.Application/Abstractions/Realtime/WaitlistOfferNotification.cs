namespace PatientBooking.Api.Application.Abstractions.Realtime;

// No PII. PatientUserId only routes the message to the patient's connections and is never sent to a client.
public sealed record WaitlistOfferNotification(
    int WaitlistEntryId,
    int ClinicId,
    string PatientUserId,
    DateTimeOffset SlotStartUtc,
    DateTimeOffset SlotEndUtc,
    DateTimeOffset OfferExpiresAtUtc
);
