using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Http.Resilience;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Runs with no Docker: the registered typed client and its resilience pipeline, with only the network stubbed.
public sealed class BreachedPasswordCheckerTests
{
    private const string Password = "password";

    // SHA-1 of Password without its first five characters.
    private const string PasswordHashSuffix = "1E4C9B93F3F0682250B6CF8331B7EE68FD8";

    // Turns a hang into a failure.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task IsBreachedAsync_SuffixInRangeResponse_ReturnsTrue()
    {
        using StubHandler handler = new(
            _ => Task.FromResult(new HttpResponseMessage { Content = new StringContent($"{PasswordHashSuffix}:3\r\n") })
        );
        await using ServiceProvider services = BuildServices(handler);
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();

        var breached = await checker.IsBreachedAsync(Password, TestContext.Current.CancellationToken);

        Assert.True(breached);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task IsBreachedAsync_ServiceNeverAnswers_ReturnsFalse()
    {
        using StubHandler handler = new(
            async ct =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage();
            }
        );
        await using ServiceProvider services = BuildServices(handler);
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();

        var breached = await checker.IsBreachedAsync(Password, TestContext.Current.CancellationToken);

        Assert.False(breached);
        Assert.NotEqual(0, handler.Requests);
    }

    [Fact]
    public async Task IsBreachedAsync_BodyNeverCompletes_ReturnsFalse()
    {
        using StubHandler handler = new(
            _ => Task.FromResult(new HttpResponseMessage { Content = new NeverCompletingContent() })
        );
        await using ServiceProvider services = BuildServices(handler);
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();

        var breached = await checker
            .IsBreachedAsync(Password, TestContext.Current.CancellationToken)
            .WaitAsync(HangGuard, TestContext.Current.CancellationToken);

        Assert.False(breached);
        Assert.NotEqual(0, handler.Requests);
    }

    [Fact]
    public async Task IsBreachedAsync_CallerCancels_Throws()
    {
        TaskCompletionSource called = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using StubHandler handler = new(
            async ct =>
            {
                called.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage();
            }
        );
        await using ServiceProvider services = BuildServices(handler);
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<bool> check = checker.IsBreachedAsync(Password, caller.Token);
        await called.Task.WaitAsync(HangGuard, TestContext.Current.CancellationToken);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => check.WaitAsync(HangGuard, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task IsBreachedAsync_UnsupportedCharset_StillFindsSuffix()
    {
        using StubHandler handler = new(
            _ =>
            {
                StringContent content = new($"{PasswordHashSuffix}:3\r\n");
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "x-unsupported" };
                return Task.FromResult(new HttpResponseMessage { Content = content });
            }
        );
        await using ServiceProvider services = BuildServices(handler);
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();

        var breached = await checker.IsBreachedAsync(Password, TestContext.Current.CancellationToken);

        Assert.True(breached);
    }

    [Fact]
    public async Task IsBreachedAsync_CircuitOpen_ReturnsFalseWithoutCallingService()
    {
        using StubHandler handler = new(
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
        );
        await using ServiceProvider services = BuildServices(
            handler,
            options =>
            {
                options.CircuitBreaker.MinimumThroughput = 2;
                options.CircuitBreaker.BreakDuration = TimeSpan.FromMinutes(5);
            }
        );
        IBreachedPasswordChecker checker = services.GetRequiredService<IBreachedPasswordChecker>();

        // One call makes enough failed attempts to open the lowered breaker.
        await checker.IsBreachedAsync(Password, TestContext.Current.CancellationToken);
        var requestsBefore = handler.Requests;
        var breached = await checker.IsBreachedAsync(Password, TestContext.Current.CancellationToken);

        Assert.False(breached);
        Assert.NotEqual(0, requestsBefore);
        Assert.Equal(requestsBefore, handler.Requests);
    }

    private static ServiceProvider BuildServices(
        HttpMessageHandler primaryHandler,
        Action<HttpStandardResilienceOptions>? configureResilience = null
    )
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddInfrastructure(
            new ConfigurationBuilder().Build(),
            new HostingEnvironment { EnvironmentName = "Testing" },
            isBuildTimeTooling: true
        );

        // The typed client is named after its service type.
        services
            .AddHttpClient(nameof(IBreachedPasswordChecker))
            .ConfigurePrimaryHttpMessageHandler(() => primaryHandler);

        if (configureResilience is not null)
        {
            // The standard resilience handler names its options "<client>-standard".
            services.Configure($"{nameof(IBreachedPasswordChecker)}-standard", configureResilience);
        }

        return services.BuildServiceProvider();
    }

    // Writes nothing and finishes only when the reader gives up.
    private sealed class NeverCompletingContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken
        ) => Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int requests;

        public int Requests => Volatile.Read(ref requests);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Interlocked.Increment(ref requests);
            return respond(cancellationToken);
        }
    }
}
