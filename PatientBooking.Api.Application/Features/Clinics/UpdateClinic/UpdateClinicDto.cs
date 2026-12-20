namespace PatientBooking.Api.Application.Features.Clinics.UpdateClinic;

/// <summary>Request payload for updating an existing clinic.</summary>
public sealed record UpdateClinicDto
{
    /// <summary>Updated clinic name (non-empty, up to 255 characters, unique case-insensitively).</summary>
    public required string Name { get; set; }
    /// <summary>Updated clinic street address (non-empty, up to 255 characters).</summary>
    public required string Address { get; set; }
}
