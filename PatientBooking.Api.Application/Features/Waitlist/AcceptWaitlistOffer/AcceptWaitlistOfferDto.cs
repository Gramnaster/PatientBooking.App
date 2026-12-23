namespace PatientBooking.Api.Application.Features.Waitlist.AcceptWaitlistOffer;

/// <summary>Optional request payload for accepting a waitlist offer.</summary>
public sealed record AcceptWaitlistOfferDto
{
    /// <summary>The <c>offerExpiresAtUtc</c> of the offer the patient saw, compared to the millisecond. Omit to accept whatever offer is open.</summary>
    public DateTimeOffset? OfferExpiresAtUtc { get; init; }
}
