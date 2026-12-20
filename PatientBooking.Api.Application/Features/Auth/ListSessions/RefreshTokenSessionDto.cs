namespace PatientBooking.Api.Application.Features.Auth.ListSessions;

/// <summary>Represents an active refresh token session belonging to the authenticated user.</summary>
public sealed record RefreshTokenSessionDto
{
    /// <summary>Unique identifier of the session.</summary>
    public int Id { get; set; }
    /// <summary>UTC timestamp when the session was created.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
    /// <summary>UTC timestamp when the session expires.</summary>
    public DateTimeOffset ExpiresAtUtc { get; set; }
}
