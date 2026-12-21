namespace PatientBooking.Api.Application.Abstractions.Identity;

// UserId binds a registration challenge to the authenticated caller; it is null for login.
public sealed record PasskeyChallenge(string? UserId, string State);
