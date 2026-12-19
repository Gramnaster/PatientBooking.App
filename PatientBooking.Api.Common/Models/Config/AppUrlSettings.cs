using System.Diagnostics.CodeAnalysis;

namespace PatientBooking.Api.Common.Models.Config;

// Bound from "App". Required outside Development so email links never trust the request's Host header.
public class AppUrlSettings
{
    [SuppressMessage("Design", "CA1056", Justification = "Bound from configuration as text and validated at startup.")]
    public string PublicBaseUrl { get; set; } = string.Empty;
}
