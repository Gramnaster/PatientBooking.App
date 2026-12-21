namespace PatientBooking.Api.Application.Abstractions.Identity;

public enum PasskeyChallengeStatus
{
    Found,

    // Unknown, expired, already consumed, wrong purpose, or malformed token.
    Missing,

    // The store itself cannot be reached. Callers fail closed.
    Unavailable,
}
