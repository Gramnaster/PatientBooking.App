using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Employees.Common;

/// <summary>Represents a clinic employee returned by the API.</summary>
public sealed record GetEmployeeDto
{
    /// <summary>Unique identifier of the employee record.</summary>
    public required int Id { get; set; }
    /// <summary>Employee email address.</summary>
    public required string Email { get; set; }
    /// <summary>Employee first name.</summary>
    public required string FirstName { get; set; }
    /// <summary>Employee last name.</summary>
    public required string LastName { get; set; }
    /// <summary>Assigned employee number.</summary>
    public required string EmployeeNumber { get; set; }
    /// <summary>Identifier of the clinic the employee belongs to.</summary>
    public required int ClinicId { get; set; }
}
