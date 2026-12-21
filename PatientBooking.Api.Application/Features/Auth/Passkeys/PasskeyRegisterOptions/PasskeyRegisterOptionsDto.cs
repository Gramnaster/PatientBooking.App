using System.ComponentModel.DataAnnotations;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyRegisterOptions;

/// <summary>Request payload for starting a passkey registration.</summary>
public sealed class PasskeyRegisterOptionsDto
{
    /// <summary>The caller's current password. Required: accounts without a password must set one before enrolling a passkey.</summary>
    [MaxLength(PasswordPolicy.MaximumUtf16Length)]
    public string CurrentPassword { get; set; } = string.Empty;
}
