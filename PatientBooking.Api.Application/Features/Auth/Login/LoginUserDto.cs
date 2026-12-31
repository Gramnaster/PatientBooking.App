using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Login;

/// <summary>Request payload for signing in with email and password.</summary>
public sealed class LoginUserDto
{
    /// <summary>Account email address.</summary>
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    /// <summary>Account password.</summary>
    [Required, MaxLength(PasswordPolicy.MaximumUtf16Length)]
    public string Password { get; set; } = string.Empty;
}
