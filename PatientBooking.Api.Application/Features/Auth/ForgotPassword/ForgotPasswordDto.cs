using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.ForgotPassword;

/// <summary>Inbound shape for POST /api/auth/forgot-password.</summary>
public sealed class ForgotPasswordDto
{
    /// <summary>Email address associated with the account requesting a password reset.</summary>
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
}
