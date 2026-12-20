using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Application.Features.Auth.Common;

/// <summary>Inbound shape shared by POST /api/auth/2fa/enable and POST /api/auth/2fa/login.</summary>
public sealed record TwoFactorCodeDto
{
    /// <summary>Either a 6-digit TOTP authenticator code or a recovery code.</summary>
    [Required]
    public string Code { get; set; } = string.Empty;
}
