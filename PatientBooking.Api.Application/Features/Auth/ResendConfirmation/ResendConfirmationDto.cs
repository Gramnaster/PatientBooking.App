using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Application.Features.Auth.ResendConfirmation;

public class ResendConfirmationDto
{
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;
}
