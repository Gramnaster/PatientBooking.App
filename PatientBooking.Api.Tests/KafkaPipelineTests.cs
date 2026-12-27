using System.Globalization;
using System.Net.Http.Json;
using PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;
using PatientBooking.Api.Realtime.Contracts;
using PatientBooking.Api.Tests.Infrastructure;
using Testcontainers.Kafka;
using Xunit;

namespace PatientBooking.Api.Tests;

// The whole path on one real host: HTTP request → outbox → broker → projection → endpoint and hub.
[Collection(SignalRClinicOpsCollection.Name)]
public sealed class KafkaPipelineTests(SignalRClinicOpsFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan BrokerStartTimeout = TimeSpan.FromMinutes(2);

    // Covers the 30 second dispatch backoff, topic creation and the consumer group join.
    private static readonly TimeSpan ProjectionTimeout = TimeSpan.FromSeconds(120);

    // The API gets the address before the broker exists, so the port must be known up front.
    private readonly int port = KafkaTestFixture.GetFreeTcpPort();
    private KafkaContainer broker = null!;

    public ValueTask InitializeAsync()
    {
        broker = new KafkaBuilder("apache/kafka:4.4.0").WithPortBinding(port, KafkaBuilder.KafkaPort).Build();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => broker.DisposeAsync();

    [Fact]
    public async Task Lifecycle_BrokerStartsAfterTheBookings_ReachesMetricsEndpointAndKpiTick()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using SignalRHost host = fixture.CreateHost(
            cacheConnectionString: string.Empty,
            builder => builder.UseSetting("ConnectionStrings:kafka", $"127.0.0.1:{port}")
        );
        SignalRAccount staff = employee with { Client = fixture.CreateHttpClient(host.BaseAddress, employee.Token) };
        SignalRAccount booker = patient with { Client = fixture.CreateHttpClient(host.BaseAddress, patient.Token) };
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(host, () => staff.Token),
            ct
        );

        int completed = await SignalRClinicOpsFixture.BookAsync(booker, clinicId, 9, ct);
        int cancelled = await SignalRClinicOpsFixture.BookAsync(booker, clinicId, 10, ct);
        await SignalRClinicOpsFixture.CheckInAsync(staff, clinicId, completed, ct);
        await PostTransitionAsync(staff.Client, clinicId, completed, "start", ct);
        await PostTransitionAsync(staff.Client, clinicId, completed, "complete", ct);
        using HttpResponseMessage cancel = await staff.Client.DeleteAsync(BookingUri(clinicId, cancelled), ct);
        cancel.EnsureSuccessStatusCode();
        ClinicAnalyticsDto before = await GetAnalyticsAsync(staff.Client, clinicId, ct);

        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(BrokerStartTimeout);
            await broker.StartAsync(timeout.Token);
        }

        IReadOnlyList<object> seen = await probe.ReadUntilAsync(
            e => e is ClinicKpiTickDto { CreatedCount: 2, CompletedCount: 1, CancelledCount: 1 },
            ProjectionTimeout,
            ct
        );
        ClinicKpiTickDto tick = Assert.IsType<ClinicKpiTickDto>(seen[^1]);
        ClinicAnalyticsDto after = await GetAnalyticsAsync(staff.Client, clinicId, ct);

        Assert.Equal(0, before.CreatedCount);
        Assert.Equal(clinicId, tick.ClinicId);
        Assert.Equal(2, after.CreatedCount);
        Assert.Equal(1, after.CheckedInCount);
        Assert.Equal(1, after.CompletedCount);
        Assert.Equal(1, after.CancelledCount);
        Assert.Equal(0, after.NoShowCount);
        Assert.NotNull(after.AverageWaitSeconds);
        Assert.Equal(95.00m, after.ConfirmedRevenue);
        Assert.Equal(after.ConfirmedRevenue, tick.ConfirmedRevenue);
    }

    private static Uri BookingUri(int clinicId, int bookingId, string action = "") =>
        new(
            string.Create(CultureInfo.InvariantCulture, $"/api/clinic/{clinicId}/booking/{bookingId}{action}"),
            UriKind.Relative
        );

    private static async Task PostTransitionAsync(
        HttpClient staff,
        int clinicId,
        int bookingId,
        string action,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await staff.PostAsync(
            BookingUri(clinicId, bookingId, $"/{action}"),
            content: null,
            ct
        );
        response.EnsureSuccessStatusCode();
    }

    // One day either side of today, so a run across midnight UTC reads every event.
    private static async Task<ClinicAnalyticsDto> GetAnalyticsAsync(HttpClient staff, int clinicId, CancellationToken ct)
    {
        DateOnly today = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime);
        Uri uri = new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"/api/clinic/{clinicId}/analytics?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}"
            ),
            UriKind.Relative
        );
        ClinicAnalyticsDto? analytics = await staff.GetFromJsonAsync<ClinicAnalyticsDto>(uri, ct);
        Assert.NotNull(analytics);
        return analytics;
    }
}
