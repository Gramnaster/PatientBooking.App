using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class WaitlistOptions
{
    // Also the immutable TTL of the waitlist-offer-expiry queue, so a changed value needs that queue replaced.
    // See docs/deployment.md.
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public TimeSpan OfferTtl { get; set; } = TimeSpan.FromMinutes(15);
}
