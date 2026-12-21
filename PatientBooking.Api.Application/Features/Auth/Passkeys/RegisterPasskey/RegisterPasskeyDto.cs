using System.ComponentModel.DataAnnotations;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.RegisterPasskey;

/// <summary>Request payload for finishing a passkey registration.</summary>
public sealed class RegisterPasskeyDto
{
    /// <summary>The challengeToken returned by the registration options route.</summary>
    [Required, MaxLength(PasskeyLimits.ChallengeTokenMaxLength)]
    public string ChallengeToken { get; set; } = string.Empty;

    /// <summary>The credential from navigator.credentials.create, serialized as JSON (PublicKeyCredential.toJSON).</summary>
    [Required, MaxLength(PasskeyLimits.CredentialMaxLength)]
    public string Credential { get; set; } = string.Empty;

    /// <summary>Optional friendly name shown in the passkey list, such as "Work laptop".</summary>
    [MaxLength(PasskeyLimits.NameMaxLength)]
    public string? Name { get; set; }
}
