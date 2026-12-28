using System.Collections.Concurrent;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Tests.Infrastructure;

// Stands in for Google: an ID token is valid only after a test registers the identity behind it.
public sealed class FakeGoogleTokenValidator : IGoogleTokenValidator
{
    private readonly ConcurrentDictionary<string, GoogleIdentity> identities = new(StringComparer.Ordinal);

    public string IssueIdToken(GoogleIdentity identity)
    {
        string idToken = Guid.NewGuid().ToString("N");
        identities[idToken] = identity;
        return idToken;
    }

    public Task<GoogleIdentity?> ValidateAsync(string idToken) =>
        Task.FromResult(identities.GetValueOrDefault(idToken));
}
