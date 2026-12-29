using Xunit;

namespace PatientBooking.ConformanceTests;

// A second API that does not trust loopback, started once for the proxy tests on the collection's containers.
public sealed class UntrustedProxyHost(ConformanceFixture fixture) : IAsyncLifetime
{
    private ApiProcess? api;

    public Uri BaseAddress => api!.BaseAddress;

    public async ValueTask InitializeAsync()
    {
        // 203.0.113.0/24 is reserved for documentation, so no real peer is ever inside it.
        Dictionary<string, string> overrides = new(StringComparer.Ordinal)
        {
            ["ForwardedHeaders__TrustedProxies__0"] = "203.0.113.0/24",
        };
        api = await fixture.StartApiAsync(overrides, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (api is not null)
        {
            await api.DisposeAsync();
        }
    }
}
