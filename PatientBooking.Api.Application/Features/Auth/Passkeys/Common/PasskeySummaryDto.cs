namespace PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

/// <summary>A registered passkey. Never carries the public key or other credential secrets.</summary>
public sealed class PasskeySummaryDto
{
    /// <summary>Credential identifier, base64url encoded. Use it with the delete route.</summary>
    public string CredentialId { get; set; } = string.Empty;

    /// <summary>Friendly name given at registration, when one was supplied.</summary>
    public string? Name { get; set; }

    /// <summary>When the passkey was registered.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
