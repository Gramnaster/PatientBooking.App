using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Register;

/// <summary>Request payload for registering a new patient account.</summary>
public sealed class RegisterUserDto
{
    /// <summary>Valid, unique email address for the new account.</summary>
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
    /// <summary>Account password (15 to 128 characters, any character classes, and not found in known breaches).</summary>
    [Required]
    [MaxLength(PasswordPolicy.MaximumUtf16Length)]
    public string Password { get; set; } = string.Empty;
    /// <summary>User first name (up to 100 characters).</summary>
    [Required, MaxLength(100)]
    public string FirstName { get; set; } = string.Empty;
    /// <summary>User last name (up to 100 characters).</summary>
    [Required, MaxLength(100)]
    public string LastName { get; set; } = string.Empty;
}
