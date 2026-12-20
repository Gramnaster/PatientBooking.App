namespace PatientBooking.Api.Application.Features.Employees.CreateEmployee;

/// <summary>Request payload for creating a new clinic employee account.</summary>
public record CreateEmployeeDto
{
    /// <summary>Employee email address.</summary>
    public required string Email { get; set; }
    /// <summary>Initial password (at least 8 characters with uppercase, lowercase, digit, symbol, and not found in known breaches).</summary>
    public required string Password { get; set; }
    /// <summary>Employee first name (up to 100 characters).</summary>
    public required string FirstName { get; set; }
    /// <summary>Employee last name (up to 100 characters).</summary>
    public required string LastName { get; set; }
    /// <summary>Identifier of the clinic the employee will be assigned to (must be greater than 0).</summary>
    public required int ClinicId { get; set; }
}
