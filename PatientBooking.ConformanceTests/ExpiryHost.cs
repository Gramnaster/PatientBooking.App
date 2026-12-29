using Xunit;

namespace PatientBooking.ConformanceTests;

// An API with a short offer lifetime, which is a queue argument, so it needs its own vhost and database.
public sealed class ExpiryHost(ConformanceFixture shared) : IAsyncLifetime
{
    private ConformanceFixture? fixture;

    public ConformanceFixture Fixture => fixture!;

    public async ValueTask InitializeAsync()
    {
        Dictionary<string, string> overrides = new(StringComparer.Ordinal)
        {
            // Long enough for a slow runner to make a batch and fire at it while its offers are open.
            ["Waitlist__OfferTtl"] = "00:00:15",
            // The expiry race holds one consumer per offer in a batch.
            ["WorkflowMessaging__ConsumerConcurrency"] = "10",
        };
        fixture = await shared.StartIsolatedAsync(overrides, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (fixture is not null)
        {
            await fixture.DisposeAsync();
        }
    }
}
