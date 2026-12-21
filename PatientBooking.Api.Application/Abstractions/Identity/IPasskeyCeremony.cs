using Microsoft.AspNetCore.Identity;

namespace PatientBooking.Api.Application.Abstractions.Identity;

// Wraps Identity's stateless passkey handler, which needs the HttpContext that Application cannot see.
// Every Verify method returns null on any failure so callers cannot tell why a ceremony was rejected.
public interface IPasskeyCeremony
{
    Task<PasskeyOptions> CreateRegistrationOptionsAsync(
        string userId,
        string userName,
        string displayName,
        CancellationToken ct
    );

    // Usernameless: the authenticator picks the discoverable credential, so the options reveal nothing about accounts.
    Task<PasskeyOptions> CreateLoginOptionsAsync(CancellationToken ct);

    // Succeeds only when the attestation is valid and was created for expectedUserId.
    Task<UserPasskeyInfo?> VerifyRegistrationAsync(
        string credentialJson,
        string state,
        string expectedUserId,
        CancellationToken ct
    );

    Task<PasskeyLoginVerification?> VerifyLoginAsync(string credentialJson, string state, CancellationToken ct);
}
