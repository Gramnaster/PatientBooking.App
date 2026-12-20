namespace PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;

/// <summary>Outbound shape returned by POST /api/auth/2fa/enable containing one-time recovery codes.</summary>
public sealed record TwoFactorEnabledDto
{
    /// <summary>One-time plaintext recovery codes generated when two-factor authentication is enabled (not retrievable again).</summary>
    public IEnumerable<string> RecoveryCodes { get; set; } = [];
}
