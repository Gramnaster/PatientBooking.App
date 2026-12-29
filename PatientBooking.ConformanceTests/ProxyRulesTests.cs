using System.Globalization;
using System.Net;
using Xunit;

namespace PatientBooking.ConformanceTests;

// The rate limiter counts by client address, so these show which forwarded addresses the API believes.
[Collection(ConformanceCollection.Name)]
public sealed class ProxyRulesTests(ConformanceFixture fixture, UntrustedProxyHost untrusted)
    : IClassFixture<UntrustedProxyHost>
{
    // More than the 100 permits and 10 queued requests of one window.
    private const int Burst = 120;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task RateLimit_UntrustedPeerForgingAddresses_SharesOneWindow()
    {
        using HttpClient client = ConformanceFixture.CreateBareClient(untrusted.BaseAddress);

        using HttpResponseMessage? rejection = await FirstRejectionAsync(
            client,
            i => string.Create(CultureInfo.InvariantCulture, $"192.0.2.{i + 1}")
        );

        Assert.NotNull(rejection);
        await ProblemAssert.MatchesAsync(rejection, HttpStatusCode.TooManyRequests, code: null);
        Assert.InRange(
            rejection.Headers.RetryAfter?.Delta ?? TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromMinutes(1)
        );
    }

    [Fact]
    public async Task RateLimit_OneClientExhausted_DoesNotStopAnother()
    {
        using HttpClient client = ConformanceFixture.CreateBareClient(fixture.BaseAddress);
        using HttpResponseMessage? rejection = await FirstRejectionAsync(client, _ => "198.51.100.10");
        Assert.NotNull(rejection);

        // A queued request would time out here, so an answer means this client has its own window.
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken
        );
        timeout.CancelAfter(RequestTimeout);
        using HttpResponseMessage response = await SendAsync(client, "198.51.100.20", timeout.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RateLimit_ClientPrependingForgedAddresses_IsCountedByItsRealAddress()
    {
        const string victim = "198.51.100.40";
        const string attacker = "198.51.100.30";
        using HttpClient client = ConformanceFixture.CreateBareClient(fixture.BaseAddress);
        HttpStatusCode? victimStatus = null;
        HttpStatusCode? attackerStatus = null;

        // Probed while the queue is still full, so an exhausted address is refused at once instead of queued.
        using HttpResponseMessage? rejection = await FirstRejectionAsync(
            client,
            _ => $"{victim}, {attacker}",
            async ct =>
            {
                using HttpResponseMessage asVictim = await SendAsync(client, victim, ct);
                using HttpResponseMessage asAttacker = await SendAsync(client, attacker, ct);
                victimStatus = asVictim.StatusCode;
                attackerStatus = asAttacker.StatusCode;
            }
        );

        Assert.NotNull(rejection);
        Assert.Equal(HttpStatusCode.Unauthorized, victimStatus);
        Assert.Equal(HttpStatusCode.TooManyRequests, attackerStatus);
    }

    // An anonymous call to a signed-in route is cheap, and it is counted before authentication refuses it.
    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string forwardedFor,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/Auth/sessions", UriKind.Relative));
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Headers.Add("X-Forwarded-Proto", "https");
        return await client.SendAsync(request, ct);
    }

    // Sends the burst at once, and abandons what is still queued for the next window as soon as one is refused.
    private static async Task<HttpResponseMessage?> FirstRejectionAsync(
        HttpClient client,
        Func<int, string> forwardedFor,
        Func<CancellationToken, Task>? whileQueueFull = null
    )
    {
        using CancellationTokenSource burst = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken
        );
        burst.CancelAfter(RequestTimeout);
        Task<HttpResponseMessage>[] pending =
        [
            .. Enumerable.Range(0, Burst).Select(i => SendAsync(client, forwardedFor(i), burst.Token)),
        ];
        HttpResponseMessage? rejection = null;

        await foreach (Task<HttpResponseMessage> completed in Task.WhenEach(pending))
        {
            // Cancelling a queued request can also surface as a fault, which no longer matters once one was refused.
            if (completed.IsCanceled || (completed.IsFaulted && rejection is not null))
            {
                continue;
            }

            HttpResponseMessage response = await completed;
            if (rejection is null && response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                rejection = response;
                if (whileQueueFull is not null)
                {
                    await whileQueueFull(burst.Token);
                }

                await burst.CancelAsync();
            }
            else
            {
                response.Dispose();
            }
        }

        return rejection;
    }
}
