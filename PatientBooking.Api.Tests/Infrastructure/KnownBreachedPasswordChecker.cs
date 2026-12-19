using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Tests.Infrastructure;

// Stands in for HIBP at the outside boundary so tests never call api.pwnedpasswords.com.
internal sealed class KnownBreachedPasswordChecker(string breachedPassword) : IBreachedPasswordChecker
{
    public Task<bool> IsBreachedAsync(string password, CancellationToken ct) =>
        Task.FromResult(string.Equals(password, breachedPassword, StringComparison.Ordinal));
}
