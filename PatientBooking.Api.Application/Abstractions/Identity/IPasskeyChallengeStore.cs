namespace PatientBooking.Api.Application.Abstractions.Identity;

// Short-lived, strictly single-use storage for WebAuthn ceremony state.
public interface IPasskeyChallengeStore
{
    // Returns the opaque challenge token, or null when the store is unavailable.
    Task<string?> StoreAsync(PasskeyChallengePurpose purpose, string? userId, string state, CancellationToken ct);

    // Atomically reads and deletes the entry, so a token works once.
    Task<PasskeyChallengeLookup> ConsumeAsync(PasskeyChallengePurpose purpose, string token, CancellationToken ct);
}
