using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Realtime.Contracts;
using PatientBooking.Api.Tests.Infrastructure;
using Serilog.Core;
using Testcontainers.Redis;
using Xunit;

namespace PatientBooking.Api.Tests;

// The backplane, the access token's trail, and booking writes when realtime misbehaves.
[Collection(SignalRClinicOpsCollection.Name)]
public sealed class SignalRClinicOpsResilienceTests(SignalRClinicOpsFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public async Task Booking_OnOneInstance_ReachesTheMessagePackClientAndStreamOnTheOther()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostB, () => employee.Token).AddMessagePackProtocol(),
            ct
        );
        // One deadline from before the stream starts, so its 30 s reconcile can never explain the push.
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(HubProbe.Timeout);
        (ChannelReader<ClinicBoardSnapshotDto> stream, ClinicBoardSnapshotDto empty) = await probe.WatchBoardAsync(
            clinicId,
            SignalRClinicOpsFixture.Date,
            deadline.Token
        );

        int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);
        ClinicBoardSnapshotDto pushed = await HubProbe.ReadNextAsync(stream, deadline.Token);

        await probe.ReadUntilBookingAsync(bookingId, ct);
        Assert.Empty(empty.Slots);
        Assert.Equal(bookingId, Assert.Single(pushed.Slots).BookingId);
    }

    [Fact]
    public async Task QueryStringToken_AppearsInNeitherActivitiesNorLogs()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        Channel<Activity> stopped = Channel.CreateUnbounded<Activity>();
        using ActivityListener listener = new()
        {
            // The client's own activities are not the server's trail.
            ShouldListenTo =
                source => source.Name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) &&
                    !source.Name.EndsWith(".Client", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => stopped.Writer.TryWrite(activity),
        };
        ActivitySource.AddActivityListener(listener);
        InMemoryLogSink sink = new();
        await using SignalRHost host = fixture.CreateHost(string.Empty, builder =>
        {
            // Framework logs at Information, as appsettings.json leaves them outside Development.
            builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft", "Information");
            builder.ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(sink));
        });

        await using (HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(host, accessToken: null, "?access_token=" + employee.Token),
            ct
        ))
        {
            await probe.WatchBoardAsync(clinicId, SignalRClinicOpsFixture.Date, ct);
        }

        // The WebSocket request's activity stops only once the socket has closed.
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(HubProbe.Timeout);
        List<Activity> activities = [];
        // The listener is process-wide, so another host's late request must not count.
        string port = host.BaseAddress.Port.ToString(CultureInfo.InvariantCulture);
        while (!activities.Exists(activity => IsRequestTo(activity, "/hubs/clinic-ops")))
        {
            Activity next = await stopped.Reader.ReadAsync(deadline.Token);
            if (string.Equals(next.GetTagItem("server.port")?.ToString(), port, StringComparison.Ordinal))
            {
                activities.Add(next);
            }
        }

        Activity socket = activities.First(activity => IsRequestTo(activity, "/hubs/clinic-ops"));
        string? query = socket.GetTagItem("url.query")?.ToString();
        Assert.Contains("access_token=REDACTED", query, StringComparison.Ordinal);
        Assert.Contains(activities, activity => IsRequestTo(activity, "/hubs/clinic-ops/negotiate"));
        IReadOnlyList<string> lines = sink.Lines;
        Assert.Contains(lines, line => line.Contains("/hubs/clinic-ops", StringComparison.Ordinal));
        // The quoted whole path, which the negotiate line cannot satisfy.
        Assert.Contains(lines, line => line.Contains("Path=\"/hubs/clinic-ops\"", StringComparison.Ordinal));

        string signature = employee.Token[(employee.Token.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
        foreach (string text in lines.Concat(activities.Select(Describe)))
        {
            Assert.DoesNotContain(signature, text, StringComparison.Ordinal);
            Assert.DoesNotContain(employee.Token, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RolledBackBooking_SendsNoHubEvent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        CommitFailureInterceptor interceptor = new();
        await using SignalRHost host = fixture.CreateHost(
            string.Empty,
            builder => builder.ConfigureTestServices(
                services => services.ConfigureDbContext<PatientBookingDbContext>(
                    options => options.AddInterceptors(interceptor)
                )
            )
        );
        using HttpClient client = fixture.CreateHttpClient(host.BaseAddress, patient.Token);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(host, () => employee.Token),
            ct
        );

        await using HubProbe patientProbe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(host, () => patient.Token),
            ct
        );

        interceptor.Armed = true;
        using HttpResponseMessage failed = await SignalRClinicOpsFixture.PostBookingAsync(
            client,
            clinicId,
            SignalRClinicOpsFixture.Monday.AddHours(9),
            ct
        );
        interceptor.Armed = false;
        int committed = await BookOnAsync(client, clinicId, 10, ct);
        IReadOnlyList<object> seen = await probe.ReadUntilBookingAsync(committed, ct);

        IReadOnlyList<object> seenByPatient = await patientProbe.ReadUntilBookingAsync(committed, ct);

        Assert.Equal(1, interceptor.Failures);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Single(seen);
        Assert.Single(seenByPatient);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.Equal(1, await db.Bookings.CountAsync(b => b.ClinicId == clinicId, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HubThatStallsOrThrows_DoesNotStallOrFailBookingWrites(bool throws)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        HubFault fault = new(throws);
        await using SignalRHost host = fixture.CreateHost(string.Empty, builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(fault);
            services.AddSingleton(typeof(HubLifetimeManager<>), typeof(FaultyHubLifetimeManager<>));
        }));
        using HttpClient client = fixture.CreateHttpClient(host.BaseAddress, patient.Token);
        try
        {
            await BookOnAsync(client, clinicId, 9, ct).WaitAsync(HubProbe.Timeout, ct);
            await fault.Hit.WaitAsync(HubProbe.Timeout, ct);

            // With the dispatcher now stuck or past a failure, the next write is still unaffected.
            await BookOnAsync(client, clinicId, 10, ct).WaitAsync(HubProbe.Timeout, ct);
        }
        finally
        {
            fault.Release();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HubWhoseGroupSendsStallOrThrow_StillDeliversToThePatient(bool throws)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        HubFault fault = new(throws, groupsOnly: true);
        await using SignalRHost host = fixture.CreateHost(string.Empty, builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(fault);
            services.AddSingleton(typeof(HubLifetimeManager<>), typeof(FaultyHubLifetimeManager<>));
        }));
        using HttpClient client = fixture.CreateHttpClient(host.BaseAddress, patient.Token);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(host, () => patient.Token),
            ct
        );
        try
        {
            int first = await BookOnAsync(client, clinicId, 9, ct).WaitAsync(HubProbe.Timeout, ct);
            await probe.ReadUntilBookingAsync(first, ct);
            int second = await BookOnAsync(client, clinicId, 10, ct).WaitAsync(HubProbe.Timeout, ct);
            await probe.ReadUntilBookingAsync(second, ct);

            Assert.True(fault.Hit.IsCompleted, "The group send was never faulted.");
        }
        finally
        {
            fault.Release();
        }
    }

    [Fact]
    public async Task ValkeyOutage_KeepsLocalDeliveryAndWrites_AndCrossInstanceDeliveryReturns()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);

        // A fixed port, so the container comes back at the address the hosts already have.
        int port = FreePort();
        string cache = $"127.0.0.1:{port}";
        await using RedisContainer valkey = new RedisBuilder(SignalRClinicOpsFixture.ValkeyImage)
            .WithPortBinding(port, 6379)
            .Build();
        await using SignalRHost writer = fixture.CreateHost(cache);
        await using SignalRHost other = fixture.CreateHost(cache);
        using HttpClient client = fixture.CreateHttpClient(writer.BaseAddress, patient.Token);
        DateTimeOffset slot = SignalRClinicOpsFixture.Monday.AddHours(8);
        int lastBooking = 0;

        // Valkey has never run: both clients still connect, and the writer's own client is served.
        await using HubProbe local = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(writer, () => employee.Token),
            ct
        );
        await using HubProbe remote = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(other, () => employee.Token),
            ct
        );
        await local.ReadUntilBookingAsync(await BookPromptlyAsync(), ct);

        await valkey.StartAsync(ct);
        await AssertCrossInstanceDeliveryAsync();

        await valkey.StopAsync(ct);
        await using HubProbe late = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(writer, () => employee.Token),
            ct
        );
        int duringOutage = await BookPromptlyAsync();
        await local.ReadUntilBookingAsync(duringOutage, ct);
        await late.ReadUntilBookingAsync(duringOutage, ct);

        await valkey.StartAsync(ct);
        await AssertCrossInstanceDeliveryAsync();

        async Task<int> BookPromptlyAsync()
        {
            slot = slot.AddMinutes(15);
            using HttpResponseMessage response = await SignalRClinicOpsFixture.PostBookingAsync(
                client,
                clinicId,
                slot,
                ct
            ).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            lastBooking = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetInt32();
            return lastBooking;
        }

        async Task AssertCrossInstanceDeliveryAsync()
        {
            await SignalRClinicOpsFixture.WaitForSubscribersAsync(cache, 2, ct);

            // Publishes are fire-and-forget and the publishing connection can lag the subscription, so write until one crosses.
            // Ids only grow, so anything above the last one belongs to this phase, even if it arrives at once.
            int before = lastBooking;
            int sent = 0;
            Task<IReadOnlyList<object>> received = remote.ReadUntilAsync(
                item => item is BookingStateChangedEvent changed && changed.BookingId > before,
                TimeSpan.FromSeconds(30),
                ct
            );
            while (!received.IsCompleted && sent < 20)
            {
                await BookPromptlyAsync();
                sent++;
                await Task.WhenAny(received, Task.Delay(TimeSpan.FromSeconds(1), ct));
            }

            await received;
            output.WriteLine($"Cross-instance delivery after {sent} booking(s).");
        }
    }

    private static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<int> BookOnAsync(HttpClient client, int clinicId, int hour, CancellationToken ct)
    {
        using HttpResponseMessage response = await SignalRClinicOpsFixture.PostBookingAsync(
            client,
            clinicId,
            SignalRClinicOpsFixture.Monday.AddHours(hour),
            ct
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetInt32();
    }

    private static bool IsRequestTo(Activity activity, string path) =>
        string.Equals(activity.GetTagItem("url.path")?.ToString(), path, StringComparison.Ordinal);

    private static string Describe(Activity activity) =>
        string.Join(
            ' ',
            [
                activity.DisplayName,
                activity.StatusDescription,
                .. activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"),
                .. activity.Baggage.Select(item => $"{item.Key}={item.Value}"),
                .. activity.Events.SelectMany(item => item.Tags).Select(tag => $"{tag.Key}={tag.Value}"),
            ]
        );
}
