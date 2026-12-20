using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.ResetPassword;

// Inbound shape for POST /api/auth/reset-password
// Checking for New Password goes to ResetPasswordDtoValidator.cs instead of here
/// <summary>Inbound shape for POST /api/auth/reset-password.</summary>
public class ResetPasswordDto
{
    /// <summary>Unique identity identifier of the user resetting their password.</summary>
    [Required]
    public string UserId { get; set; } = string.Empty;

    /// <summary>Password reset token issued for the user.</summary>
    [Required]
    public string Token { get; set; } = string.Empty;

    /// <summary>Replacement password (at least 8 characters with uppercase, lowercase, digit, non-alphanumeric character, and not found in known breaches).</summary>
    [Required]
    public string NewPassword { get; set; } = string.Empty;
}
