using System.ComponentModel.DataAnnotations;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;

/// <summary>Request payload for disabling two-factor sign-in.</summary>
public sealed class TwoFactorDisableDto
{
    /// <summary>The caller's current password. Required: accounts without a password must set one first.</summary>
    [Required]
    [MaxLength(PasswordPolicy.MaximumUtf16Length)]
    public string CurrentPassword { get; init; } = string.Empty;
}
