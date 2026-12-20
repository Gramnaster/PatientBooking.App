using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.Register;

/// <summary>Request payload for registering a new patient account.</summary>
public class RegisterUserDto
{
    /// <summary>Valid, unique email address for the new account.</summary>
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
    /// <summary>Account password (at least 8 characters with uppercase, lowercase, digit, non-alphanumeric character, and not found in known breaches).</summary>
    [Required, MinLength(8)]
    public string Password { get; set; } = string.Empty;
    /// <summary>User first name (up to 100 characters).</summary>
    [Required, MaxLength(100)]
    public string FirstName { get; set; } = string.Empty;
    /// <summary>User last name (up to 100 characters).</summary>
    [Required, MaxLength(100)]
    public string LastName { get; set; } = string.Empty;
}
