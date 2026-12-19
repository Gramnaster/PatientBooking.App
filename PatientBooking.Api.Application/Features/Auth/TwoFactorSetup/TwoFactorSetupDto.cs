using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;

/// <summary>
/// Outbound shape returned by GET /api/auth/2fa/setup
/// </summary>
public sealed record TwoFactorSetupDto
{
    public string SharedKey { get; set; } = string.Empty;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Opaque otpauth:// payload for QR rendering; Uri parsing would add a failure path.")]
    public string AuthenticatorUri { get; set; } = string.Empty;
}
