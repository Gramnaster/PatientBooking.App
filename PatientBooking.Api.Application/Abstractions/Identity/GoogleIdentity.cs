namespace PatientBooking.Api.Application.Abstractions.Identity;

// The verified Google ID token claims ExternalLoginAsync reads.
public sealed record GoogleIdentity(
    string Subject,
    string Email,
    bool EmailVerified,
    string? GivenName,
    string? FamilyName,
    string? HostedDomain
)
{
    // Google vouches for current ownership only of Gmail and Workspace addresses. Others were verified once, long ago.
    public bool IsEmailAuthoritative =>
        EmailVerified &&
            (!string.IsNullOrEmpty(HostedDomain) || Email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase));
}
