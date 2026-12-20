using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.ExternalLogin;

/// <summary>Request payload for signing in with an external identity provider token.</summary>
public sealed record ExternalLoginDto
{
    /// <summary>External identity provider name (for example, Google).</summary>
    [Required]
    public string Provider { get; set; } = string.Empty;

    /// <summary>Identity token issued by the external provider.</summary>
    [Required]
    public string IdToken { get; set; } = string.Empty;
}
