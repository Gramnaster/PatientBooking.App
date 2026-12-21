using System.ComponentModel.DataAnnotations;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLogin;

/// <summary>Request payload for signing in with a passkey.</summary>
public sealed class PasskeyLoginDto
{
    /// <summary>The challengeToken returned by the login options route.</summary>
    [Required, MaxLength(PasskeyLimits.ChallengeTokenMaxLength)]
    public string ChallengeToken { get; set; } = string.Empty;

    /// <summary>The credential from navigator.credentials.get, serialized as JSON (PublicKeyCredential.toJSON).</summary>
    [Required, MaxLength(PasskeyLimits.CredentialMaxLength)]
    public string Credential { get; set; } = string.Empty;
}
