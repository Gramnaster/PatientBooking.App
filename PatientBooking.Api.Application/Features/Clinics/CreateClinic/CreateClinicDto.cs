namespace PatientBooking.Api.Application.Features.Clinics.CreateClinic;

/// <summary>Request payload for creating a new clinic.</summary>
public sealed record CreateClinicDto
{
    /// <summary>Clinic name (non-empty, up to 255 characters, unique case-insensitively).</summary>
    public required string Name { get; set; }
    /// <summary>Clinic street address (non-empty, up to 255 characters).</summary>
    public required string Address { get; set; }
}
