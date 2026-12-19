namespace PatientBooking.Api.Application.Features.Clinics.UpdateClinic;

public sealed record UpdateClinicDto
{
    public required string Name { get; set; }
    public required string Address { get; set; }
}
