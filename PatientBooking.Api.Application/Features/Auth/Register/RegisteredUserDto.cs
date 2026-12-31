using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.Register;

/// <summary>Response payload returned after registering a new patient account.</summary>
public sealed class RegisteredUserDto
{
    /// <summary>Unique identity identifier of the newly created user.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Assigned medical record number for the patient.</summary>
    public string MedicalRecordNumber { get; set; } = string.Empty;
    /// <summary>Registered email address.</summary>
    public string Email { get; set; } = string.Empty;
    /// <summary>Registered first name.</summary>
    public string FirstName { get; set; } = string.Empty;
    /// <summary>Registered last name.</summary>
    public string LastName { get; set; } = string.Empty;
}
