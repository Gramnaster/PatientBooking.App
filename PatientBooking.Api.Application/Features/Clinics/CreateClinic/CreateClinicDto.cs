namespace PatientBooking.Api.Application.Features.Clinics.CreateClinic;

public record CreateClinicDto
{
    public required string Name { get; set; }
    public required string Address { get; set; }
}
