namespace PatientBooking.Api.Common.Models.Config;

// Bound from "Cors". An empty list denies every cross-origin request (fail closed).
public class CorsSettings
{
    // Exact origins such as "https://app.example.com": scheme, host, optional port, no path.
    public IReadOnlyList<string> AllowedOrigins { get; set; } = [];
}
