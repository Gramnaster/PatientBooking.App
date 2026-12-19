namespace PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

public record UpdateEmployeeDto
{
    public required int ClinicId { get; set; }
}
