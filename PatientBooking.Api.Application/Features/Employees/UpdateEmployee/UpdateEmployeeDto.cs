namespace PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

/// <summary>Request payload for updating an existing employee's clinic assignment.</summary>
public sealed record UpdateEmployeeDto
{
    /// <summary>Identifier of the clinic to assign the employee to (must be greater than 0).</summary>
    public required int ClinicId { get; set; }
}
