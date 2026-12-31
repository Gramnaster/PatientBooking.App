using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.Common;

/// <summary>Request payload carrying a refresh token to rotate or revoke.</summary>
public sealed class RefreshTokenRequestDto
{
    /// <summary>Refresh token issued by a previous authentication response.</summary>
    [Required]
    public string RefreshToken { get; set; } = string.Empty;
}
