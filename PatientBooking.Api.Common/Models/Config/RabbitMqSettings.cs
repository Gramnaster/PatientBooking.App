using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class RabbitMqSettings
{
    [Required]
    public string HostName { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 5672;

    [Required]
    public string UserName { get; set; } = "guest";

    [Required]
    public string Password { get; set; } = "guest";

    [Required]
    public string VirtualHost { get; set; } = "/";
}
