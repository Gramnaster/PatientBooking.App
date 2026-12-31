using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.Common;

/// <summary>Response payload returned from login, external login, token refresh, and two-factor completion endpoints.</summary>
public sealed class LoginResponseDto
{
    /// <summary>Issued JWT access token, or null when two-factor verification is still required.</summary>
    public string? Token { get; set; }
    /// <summary>Issued refresh token, or null when two-factor verification is still required.</summary>
    public string? RefreshToken { get; set; }
    /// <summary>Indicates whether the caller must complete a two-factor challenge before receiving session tokens.</summary>
    public bool RequiresTwoFactor { get; set; }
    /// <summary>Short-lived pending token used to complete the two-factor login step when RequiresTwoFactor is true.</summary>
    public string? PendingToken { get; set; }
}
