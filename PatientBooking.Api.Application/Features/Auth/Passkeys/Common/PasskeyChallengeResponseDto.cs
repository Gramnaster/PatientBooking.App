namespace PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

/// <summary>WebAuthn options for the browser plus the single-use token that must accompany the resulting credential.</summary>
public sealed class PasskeyChallengeResponseDto
{
    /// <summary>Opaque single-use token (valid about 60 seconds). Send it back unchanged with the credential.</summary>
    public string ChallengeToken { get; set; } = string.Empty;

    /// <summary>
    /// WebAuthn options as a JSON string. Parse it and pass it to navigator.credentials.create or get
    /// (for example through PublicKeyCredential.parseCreationOptionsFromJSON or parseRequestOptionsFromJSON).
    /// </summary>
    public string Options { get; set; } = string.Empty;
}
