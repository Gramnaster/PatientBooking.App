namespace PatientBooking.Api.Application.Abstractions.Identity;

// The verified Google ID token claims ExternalLoginAsync reads.
public sealed record GoogleIdentity(
    string Subject,
    string Email,
    bool EmailVerified,
    string? GivenName,
    string? FamilyName
);
