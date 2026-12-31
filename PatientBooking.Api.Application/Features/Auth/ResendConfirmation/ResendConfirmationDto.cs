using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Application.Features.Auth.ResendConfirmation;

/// <summary>Request payload for resending an email confirmation link.</summary>
public sealed class ResendConfirmationDto
{
    /// <summary>Email address associated with the unconfirmed account.</summary>
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
}
