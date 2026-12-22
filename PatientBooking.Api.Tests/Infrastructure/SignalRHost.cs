using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace PatientBooking.Api.Tests.Infrastructure;

// One API instance on a real Kestrel port, so hub connections use real WebSockets and real aborts.
public sealed class SignalRHost : WebApplicationFactory<Program>
{
    private readonly Action<IWebHostBuilder> configure;

    public SignalRHost(Action<IWebHostBuilder> configure)
    {
        this.configure = configure;
        UseKestrel(0);
    }

    public Uri BaseAddress =>
        new(
            Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .First()
        );

    protected override void ConfigureWebHost(IWebHostBuilder builder) => configure(builder);
}
