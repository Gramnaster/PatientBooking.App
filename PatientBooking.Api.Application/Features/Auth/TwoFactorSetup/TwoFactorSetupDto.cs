using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;

/// <summary>Outbound shape returned by GET /api/auth/2fa/setup for authenticator enrollment.</summary>
public sealed record TwoFactorSetupDto
{
    /// <summary>Base32 shared secret key for manual entry into an authenticator app.</summary>
    public string SharedKey { get; set; } = string.Empty;
    /// <summary>Otpauth URI payload used to render a QR code for authenticator app enrollment.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056", Justification = "Opaque otpauth:// payload for QR rendering; Uri parsing would add a failure path.")]
    public string AuthenticatorUri { get; set; } = string.Empty;
}
