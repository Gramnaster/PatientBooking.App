using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class EmailSettings
{
    [Required]
    public string SmtpHost { get; set; } = string.Empty;

    [Range(1, 65535)]
    public int SmtpPort { get; init; }

    public string SenderName { get; set; } = string.Empty;

    [Required, EmailAddress]
    public string SenderEmail { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
