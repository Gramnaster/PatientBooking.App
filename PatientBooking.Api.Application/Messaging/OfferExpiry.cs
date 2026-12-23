namespace PatientBooking.Api.Application.Messaging;

// OfferExpiresAtUtc identifies the offer: a later offer on the same entry has another expiry, so an old message is stale.
public sealed record OfferExpiry(int WaitlistEntryId, DateTimeOffset OfferExpiresAtUtc);
