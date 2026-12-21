namespace PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

// Request-size bounds checked before any WebAuthn parsing. A challenge token is 32 random bytes in base64url (43 characters).
public static class PasskeyLimits
{
    public const int ChallengeTokenMaxLength = 64;
    public const int CredentialMaxLength = 16 * 1024;
    public const int NameMaxLength = 100;
}
