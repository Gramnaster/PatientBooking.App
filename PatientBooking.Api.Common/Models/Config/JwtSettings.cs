using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class JwtSettings
{
    [Required]
    public string Issuer { get; set; } = string.Empty;

    [Required]
    public string Audience { get; set; } = string.Empty;

    // HS256 rejects keys under 256 bits.
    [Required, MinLength(32)]
    public string Key { get; set; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int DurationInMinutes { get; set; }

    [Range(1, int.MaxValue)]
    public int RefreshTokenDurationInDays { get; set; }

    // Hard cap on a rotated refresh-token chain, counted from the login that started it.
    [Range(1, int.MaxValue)]
    public int AbsoluteRefreshSessionDurationInDays { get; set; }
}
