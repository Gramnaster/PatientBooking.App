namespace PatientBooking.Api.Application.Features.Auth.ListSessions;

public sealed record RefreshTokenSessionDto
{
    public int Id { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
}
