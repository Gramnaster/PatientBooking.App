using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Realtime.Contracts;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Handshake, CORS, limits, and payload shape of /hubs/clinic-ops.
[Collection(SignalRClinicOpsCollection.Name)]
public sealed class SignalRClinicOpsTests(SignalRClinicOpsFixture fixture, ITestOutputHelper output)
{
    private static readonly Uri Negotiate = new("/hubs/clinic-ops/negotiate?negotiateVersion=1", UriKind.Relative);
    private static readonly Uri Clinics = new("/api/Clinic", UriKind.Relative);
    private static readonly Uri Sessions = new("/api/Auth/sessions", UriKind.Relative);

    [Fact]
    public async Task Connect_WithoutToken_IsRejectedWithUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient anonymous = fixture.CreateHttpClient(fixture.HostA.BaseAddress, token: null);
        await using HubConnection connection = SignalRClinicOpsFixture.HubBuilder(
            fixture.HostA,
            accessToken: null
        ).Build();

        using HttpResponseMessage response = await anonymous.PostAsync(Negotiate, content: null, ct);
        HttpRequestException failure = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync(ct));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
    }

    [Theory]
    [InlineData(SignalRClinicOpsFixture.AllowedCorsOrigin, true)]
    [InlineData("https://elsewhere.test", false)]
    public async Task Preflight_OnHubNegotiate_AllowsCredentialsForConfiguredOriginOnly(string origin, bool allowed)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateHttpClient(fixture.HostA.BaseAddress, token: null);
        using HttpRequestMessage preflight = new(HttpMethod.Options, Negotiate);
        preflight.Headers.Add("Origin", origin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,x-signalr-user-agent");

        using HttpResponseMessage response = await client.SendAsync(preflight, ct);

        if (allowed)
        {
            Assert.True(response.IsSuccessStatusCode, $"Preflight answered {response.StatusCode}.");
            Assert.Contains("POST", Listed(response, "Access-Control-Allow-Methods"));
            IReadOnlyList<string> headers = Listed(response, "Access-Control-Allow-Headers");
            Assert.Contains("authorization", headers, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("x-signalr-user-agent", headers, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));
        }
        else
        {
            Assert.DoesNotContain(
                response.Headers,
                header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)
            );
        }
    }

    [Fact]
    public async Task RestRoutes_AllowedOriginIncluding429_CarryCorsHeadersWithoutCredentials()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateHttpClient(fixture.HostA.BaseAddress, token: null);
        client.DefaultRequestHeaders.Add("Origin", SignalRClinicOpsFixture.AllowedCorsOrigin);

        using HttpResponseMessage ok = await client.GetAsync(Clinics, ct);
        for (int request = 1; request < 100; request++)
        {
            using HttpResponseMessage spent = await client.GetAsync(Clinics, ct);
        }

        // Ten requests wait in the limiter's queue, so one of eleven is refused at once.
        using CancellationTokenSource queued = CancellationTokenSource.CreateLinkedTokenSource(ct);
        List<Task<HttpResponseMessage>> pending =
        [
            .. Enumerable.Range(0, 11).Select(_ => client.GetAsync(Clinics, queued.Token))
        ];
        try
        {
            using HttpResponseMessage rejected = await await Task.WhenAny(pending).WaitAsync(HubProbe.Timeout, ct);

            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            foreach (HttpResponseMessage response in (HttpResponseMessage[])[ok, rejected])
            {
                Assert.Equal(
                    SignalRClinicOpsFixture.AllowedCorsOrigin,
                    Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin"))
                );
                Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
            }
        }
        finally
        {
            await queued.CancelAsync();
            await Record.ExceptionAsync(() => Task.WhenAll(pending));
            foreach (Task<HttpResponseMessage> request in pending.Where(task => task.IsCompletedSuccessfully))
            {
                (await request).Dispose();
            }
        }
    }

    [Fact]
    public async Task HubEvents_OverJsonAndMessagePack_ArriveAndMessagePackIsSmaller()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct, "Zorblat", "Quixano");
        JsonHubProtocolOptions jsonOptions = new();
        jsonOptions.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        JsonHubProtocol jsonProtocol = new(Options.Create(jsonOptions));
        MessagePackHubProtocol packProtocol = new();
        RecordingHubProtocol jsonStaffWire = new(jsonProtocol);
        RecordingHubProtocol packStaffWire = new(packProtocol);
        RecordingHubProtocol jsonPatientWire = new(jsonProtocol);
        RecordingHubProtocol packPatientWire = new(packProtocol);
        await using HubProbe json = await HubProbe.StartAsync(Recorded(employee, jsonStaffWire), ct);
        await using HubProbe packed = await HubProbe.StartAsync(Recorded(employee, packStaffWire), ct);
        await using HubProbe jsonOwn = await HubProbe.StartAsync(Recorded(patient, jsonPatientWire), ct);
        await using HubProbe packedOwn = await HubProbe.StartAsync(Recorded(patient, packPatientWire), ct);

        int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);
        await SignalRClinicOpsFixture.CheckInAsync(employee, clinicId, bookingId, ct);
        QueuePositionUpdatedEvent jsonPosition = await jsonOwn.NextAsync<QueuePositionUpdatedEvent>(
            e => e.BookingId == bookingId,
            ct
        );
        QueuePositionUpdatedEvent packedPosition = await packedOwn.NextAsync<QueuePositionUpdatedEvent>(
            e => e.BookingId == bookingId,
            ct
        );
        BookingStateChangedEvent jsonChanged = await json.NextAsync<BookingStateChangedEvent>(
            e => e.BookingId == bookingId,
            ct
        );
        ClinicBoardUpdatedEvent jsonBoard = await json.NextAsync<ClinicBoardUpdatedEvent>(
            e => e.ClinicId == clinicId,
            ct
        );
        BookingStateChangedEvent packedChanged = await packed.NextAsync<BookingStateChangedEvent>(
            e => e.BookingId == bookingId,
            ct
        );
        ClinicBoardUpdatedEvent packedBoard = await packed.NextAsync<ClinicBoardUpdatedEvent>(
            e => e.ClinicId == clinicId,
            ct
        );
        (_, ClinicBoardSnapshotDto snapshot) = await packed.WatchBoardAsync(clinicId, SignalRClinicOpsFixture.Date, ct);

        (_, ClinicBoardSnapshotDto jsonSnapshot) = await json.WatchBoardAsync(
            clinicId,
            SignalRClinicOpsFixture.Date,
            ct
        );

        Assert.Equal(jsonChanged, packedChanged);
        Assert.Equal(jsonBoard, packedBoard);
        Assert.Equal(jsonPosition, packedPosition);
        Assert.Equal(bookingId, Assert.Single(snapshot.Slots).BookingId);
        Assert.Equal(bookingId, Assert.Single(jsonSnapshot.Slots).BookingId);
        string[] personal = [patient.UserId, patient.Email, "Zorblat", "Quixano"];
        RecordingHubProtocol[] wires = [jsonStaffWire, packStaffWire, jsonPatientWire, packPatientWire];
        foreach (byte[] frame in wires.SelectMany(wire => wire.Frames))
        {
            string received = Encoding.UTF8.GetString(frame);
            foreach (string value in personal)
            {
                Assert.DoesNotContain(value, received, StringComparison.OrdinalIgnoreCase);
            }
        }

        AssertSmallerOnWire<BookingStateChangedEvent>(jsonStaffWire, packStaffWire);
        AssertSmallerOnWire<ClinicBoardUpdatedEvent>(jsonStaffWire, packStaffWire);
        AssertSmallerOnWire<ClinicBoardSnapshotDto>(jsonStaffWire, packStaffWire);
        AssertSmallerOnWire<QueuePositionUpdatedEvent>(jsonPatientWire, packPatientWire);
        foreach (object payload in (object[])[packedChanged, packedBoard, snapshot, packedPosition])
        {
            HubMessage message = payload is ClinicBoardSnapshotDto
                ? new StreamItemMessage("1", payload)
                : new InvocationMessage(payload.GetType().Name, [payload]);
            int jsonBytes = RoundTrip(jsonProtocol, message, payload, personal);
            int packBytes = RoundTrip(packProtocol, message, payload, personal);
            output.WriteLine($"{payload.GetType().Name}: JSON {jsonBytes} bytes, MessagePack {packBytes} bytes");
            Assert.True(packBytes < jsonBytes, $"{payload.GetType().Name}: {packBytes} is not below {jsonBytes}.");
        }
    }

    [Fact]
    public async Task ClinicKpiTick_Published_ReachesAdminsAndThatClinicsStaffOnly()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        (SignalRAccount otherEmployee, _) = await fixture.CreateEmployeeAsync(otherClinicId, ct);
        SignalRAccount adminAccount = await fixture.CreateAdminAsync(ct);
        SignalRAccount patientAccount = await fixture.CreatePatientAsync(ct, "Zorblat", "Quixano");
        RecordingHubProtocol jsonWire = new(new JsonHubProtocol());
        RecordingHubProtocol packWire = new(new MessagePackHubProtocol());
        await using HubProbe json = await HubProbe.StartAsync(Recorded(employee, jsonWire), ct);
        await using HubProbe packed = await HubProbe.StartAsync(Recorded(employee, packWire), ct);
        await using HubProbe admin = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostB, () => adminAccount.Token),
            ct
        );
        await using HubProbe other = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => otherEmployee.Token),
            ct
        );
        await using HubProbe patient = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patientAccount.Token),
            ct
        );
        IClinicOperationsNotifier notifier = fixture.HostA.Services.GetRequiredService<IClinicOperationsNotifier>();
        DateTimeOffset updatedAt = new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);
        ClinicKpiTickNotification tick = new(
            clinicId,
            new DateOnly(2026, 12, 21),
            CreatedCount: 6,
            CheckedInCount: 5,
            CompletedCount: 4,
            CancelledCount: 3,
            NoShowCount: 2,
            TotalWaitSeconds: 45,
            WaitSampleCount: 2,
            ConfirmedRevenue: 95.50m,
            updatedAt
        );

        notifier.PublishClinicKpiTick(tick);
        notifier.PublishClinicKpiTick(tick with { ClinicId = otherClinicId, WaitSampleCount = 0, TotalWaitSeconds = 0 });
        int bookingId = await SignalRClinicOpsFixture.BookAsync(patientAccount, clinicId, 9, ct);

        ClinicKpiTickDto expected = new(clinicId, tick.DateUtc, 6, 5, 4, 3, 2, 22.5, 95.50m, updatedAt);
        foreach (HubProbe probe in (HubProbe[])[json, packed, admin])
        {
            Assert.Equal(expected, await probe.NextAsync<ClinicKpiTickDto>(_ => true, ct));
        }

        ClinicKpiTickDto otherTick = await other.NextAsync<ClinicKpiTickDto>(_ => true, ct);
        Assert.Equal(otherClinicId, otherTick.ClinicId);
        Assert.Null(otherTick.AverageWaitSeconds);
        Assert.DoesNotContain(await patient.ReadUntilBookingAsync(bookingId, ct), e => e is ClinicKpiTickDto);

        // Money is a JSON number, and a string in MessagePack, as docs/realtime.md tells clients.
        Assert.Contains(jsonWire.Frames, f => Encoding.UTF8.GetString(f).Contains("\"confirmedRevenue\":95.50", StringComparison.Ordinal));
        Assert.Contains(packWire.Frames, f => Encoding.UTF8.GetString(f).Contains("95.50", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ClinicSlaAlert_Published_ReachesAdminsOnlyInJsonAndMessagePack()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount adminAccount = await fixture.CreateAdminAsync(ct);
        SignalRAccount patientAccount = await fixture.CreatePatientAsync(ct, "Zorblat", "Quixano");
        RecordingHubProtocol jsonWire = new(new JsonHubProtocol());
        RecordingHubProtocol packWire = new(new MessagePackHubProtocol());
        await using HubProbe json = await HubProbe.StartAsync(Recorded(adminAccount, jsonWire), ct);
        await using HubProbe packed = await HubProbe.StartAsync(Recorded(adminAccount, packWire), ct);
        await using HubProbe otherHost = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostB, () => adminAccount.Token),
            ct
        );
        await using HubProbe staff = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => employee.Token),
            ct
        );
        await using HubProbe patient = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patientAccount.Token),
            ct
        );
        DateTimeOffset end = new(2026, 12, 21, 9, 30, 0, TimeSpan.Zero);

        fixture
            .HostA
            .Services
            .GetRequiredService<IClinicOperationsNotifier>()
            .PublishClinicSlaAlert(new ClinicSlaAlertNotification(clinicId, 1800.5, 1800, 4, end.AddMinutes(-15), end));
        int bookingId = await SignalRClinicOpsFixture.BookAsync(patientAccount, clinicId, 9, ct);

        ClinicSlaAlertDto expected = new(clinicId, 1800.5, 1800, 4, end.AddMinutes(-15), end);
        foreach (HubProbe probe in (HubProbe[])[json, packed, otherHost])
        {
            Assert.Equal(expected, await probe.NextAsync<ClinicSlaAlertDto>(_ => true, ct));
        }

        Assert.DoesNotContain(await staff.ReadUntilBookingAsync(bookingId, ct), e => e is ClinicSlaAlertDto);
        Assert.DoesNotContain(await patient.ReadUntilBookingAsync(bookingId, ct), e => e is ClinicSlaAlertDto);
        AssertSmallerOnWire<ClinicSlaAlertDto>(jsonWire, packWire);
        using JsonDocument body = JsonDocument.Parse(JsonSerializer.Serialize(expected, JsonSerializerOptions.Web));
        Assert.Equal(
            ["clinicId", "averageWaitSeconds", "thresholdSeconds", "waitSampleCount", "windowStartUtc", "windowEndUtc"],
            body.RootElement.EnumerateObject().Select(p => p.Name)
        );
    }

    [Fact]
    public async Task HubPayloads_RawJson_CarryOnlyNonIdentifyingFields()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct, "Zorblat", "Quixano");
        await using HubConnection staff = SignalRClinicOpsFixture.HubBuilder(
            fixture.HostA,
            () => employee.Token
        ).Build();
        await using HubConnection own = SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patient.Token).Build();
        ChannelReader<JsonElement> changed = Listen(staff, "BookingStateChanged");
        ChannelReader<JsonElement> board = Listen(staff, "ClinicBoardUpdated");
        ChannelReader<JsonElement> ownChanged = Listen(own, "BookingStateChanged");
        ChannelReader<JsonElement> position = Listen(own, "QueuePositionUpdated");
        await staff.StartAsync(ct);
        await own.StartAsync(ct);
        await HubProbe.AwaitConnectedAsync(staff, ct);
        await HubProbe.AwaitConnectedAsync(own, ct);

        int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);
        await SignalRClinicOpsFixture.CheckInAsync(employee, clinicId, bookingId, ct);
        ChannelReader<JsonElement> stream = await staff.StreamAsChannelAsync<JsonElement>(
            "StreamClinicBoard",
            clinicId,
            SignalRClinicOpsFixture.Date,
            ct
        );
        JsonElement snapshot = await HubProbe.ReadNextAsync(stream, ct);
        JsonElement changedPayload = await HubProbe.ReadNextAsync(changed, ct);
        JsonElement boardPayload = await HubProbe.ReadNextAsync(board, ct);
        JsonElement ownPayload = await HubProbe.ReadNextAsync(ownChanged, ct);
        JsonElement positionPayload = await HubProbe.ReadNextAsync(position, ct);

        AssertFields(changedPayload, "clinicId", "date", "bookingId", "bookingNumber", "status");
        AssertFields(ownPayload, "clinicId", "date", "bookingId", "bookingNumber", "status");
        AssertFields(boardPayload, "clinicId", "date");
        AssertFields(positionPayload, "clinicId", "date", "bookingId", "position");
        AssertFields(snapshot, "clinicId", "date", "openTime", "closeTime", "slots");
        AssertFields(
            Assert.Single(snapshot.GetProperty("slots").EnumerateArray()),
            "bookingId",
            "bookingNumber",
            "status",
            "appointmentStartUtc",
            "appointmentEndUtc",
            "checkedInAtUtc",
            "consultationStartedAtUtc",
            "completedAtUtc",
            "queuePosition"
        );
        foreach (JsonElement withStatus in (JsonElement[])[
            changedPayload,
            ownPayload,
            snapshot.GetProperty("slots")[0]
        ])
        {
            Assert.Equal(JsonValueKind.String, withStatus.GetProperty("status").ValueKind);
        }

        foreach (JsonElement payload in (JsonElement[])[
            changedPayload,
            ownPayload,
            boardPayload,
            positionPayload,
            snapshot
        ])
        {
            foreach (string value in (string[])[patient.UserId, patient.Email, "Zorblat", "Quixano"])
            {
                Assert.DoesNotContain(value, payload.GetRawText(), StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task Connect_SixthConnectionOfOneUser_IsClosedAndTheFirstFiveStayUsable()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        List<HubProbe> probes = [];
        try
        {
            for (int index = 0; index < 5; index++)
            {
                probes.Add(
                    await HubProbe.StartAsync(
                        SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patient.Token),
                        ct
                    )
                );
            }

            await using HubProbe sixth = new(
                SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patient.Token).Build()
            );

            // The server may abort before or after the client finishes its handshake.
            Exception? refused = await Record.ExceptionAsync(() => sixth.Connection.StartAsync(ct));
            if (refused is null)
            {
                await sixth.Closed.WaitAsync(HubProbe.Timeout, ct);
            }

            int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);

            Assert.Equal(HubConnectionState.Disconnected, sixth.Connection.State);
            foreach (HubProbe probe in probes)
            {
                await probe.ReadUntilBookingAsync(bookingId, ct);
            }

            // Leaving frees a place under the cap.
            await probes[0].DisposeAsync();
            probes.RemoveAt(0);
            HubProbe replacement = await HubProbe.StartWhenAcceptedAsync(
                () => SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => patient.Token),
                ct
            );
            probes.Add(replacement);
            int laterBooking = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 10, ct);
            await replacement.ReadUntilBookingAsync(laterBooking, ct);
        }
        finally
        {
            foreach (HubProbe probe in probes)
            {
                await probe.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task StreamClinicBoard_FourthStreamOnOneConnection_IsRefusedUntilOneFinishes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => employee.Token),
            ct
        );
        DateOnly date = SignalRClinicOpsFixture.Date;
        using CancellationTokenSource first = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await probe.WatchBoardAsync(clinicId, date, first.Token);
        await probe.WatchBoardAsync(clinicId, date.AddDays(1), ct);
        // A refused stream must give its slot back, or the third one below would not fit.
        HubException forbidden = await Assert.ThrowsAsync<HubException>(
            () => probe.WatchBoardAsync(otherClinicId, date, ct)
        );
        await probe.WatchBoardAsync(clinicId, date.AddDays(2), ct);
        HubException full = await Assert.ThrowsAsync<HubException>(
            () => probe.WatchBoardAsync(clinicId, date.AddDays(3), ct)
        );
        await first.CancelAsync();

        Assert.Contains("Forbidden", forbidden.Message, StringComparison.Ordinal);
        Assert.Contains("Too many board streams", full.Message, StringComparison.Ordinal);

        // The server frees the slot without telling the client, so ask again until it has.
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(HubProbe.Timeout);
        ClinicBoardSnapshotDto? accepted = null;
        while (accepted is null)
        {
            deadline.Token.ThrowIfCancellationRequested();
            try
            {
                (_, accepted) = await probe.WatchBoardAsync(clinicId, date.AddDays(3), ct);
            }
            catch (HubException exception) when (exception.Message.Contains("Too many", StringComparison.Ordinal))
            {
                // Not released yet.
            }
        }

        Assert.Equal(date.AddDays(3), accepted.Date);
    }

    [Fact]
    public async Task QueryStringToken_IsAcceptedOnTheHubAndRejectedOnRest()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        using HttpClient anonymous = fixture.CreateHttpClient(fixture.HostA.BaseAddress, token: null);

        // A browser WebSocket: no negotiate request and no headers, only the query string.
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, accessToken: null, "?access_token=" + patient.Token, options =>
            {
                options.SkipNegotiation = true;
                options.Transports = HttpTransportType.WebSockets;
            }),
            ct
        );
        using HttpResponseMessage rest = await anonymous.GetAsync(
            new Uri("/api/Auth/sessions?access_token=" + patient.Token, UriKind.Relative),
            ct
        );
        using HttpResponseMessage withHeader = await patient.Client.GetAsync(Sessions, ct);

        Assert.Equal(HubConnectionState.Connected, probe.Connection.State);
        Assert.Equal(HttpStatusCode.Unauthorized, rest.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withHeader.StatusCode);
    }

    [Fact]
    public async Task HubRequests_ThirtyFirstInAMinute_Gets429WhileRestStillSucceeds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using SignalRHost host = fixture.CreateHost(string.Empty);
        using HttpClient client = fixture.CreateHttpClient(host.BaseAddress, patient.Token);

        for (int request = 1; request <= 30; request++)
        {
            using HttpResponseMessage allowed = await client.PostAsync(Negotiate, content: null, ct);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using HttpResponseMessage rejected = await client.PostAsync(Negotiate, content: null, ct);
        using HttpResponseMessage rest = await client.GetAsync(Clinics, ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, rest.StatusCode);
    }

    // A connection whose received bytes are kept by the given protocol.
    private IHubConnectionBuilder Recorded(SignalRAccount account, RecordingHubProtocol wire)
    {
        IHubConnectionBuilder builder = SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => account.Token);
        builder.Services.AddSingleton<IHubProtocol>(wire);
        return builder;
    }

    private void AssertSmallerOnWire<T>(RecordingHubProtocol json, RecordingHubProtocol packed)
    {
        int jsonBytes = json.FrameOf<T>(_ => true).Length;
        int packBytes = packed.FrameOf<T>(_ => true).Length;
        output.WriteLine($"Wire {typeof(T).Name}: JSON {jsonBytes} bytes, MessagePack {packBytes} bytes");
        Assert.True(packBytes < jsonBytes, $"{typeof(T).Name}: {packBytes} is not below {jsonBytes} on the wire.");
    }

    private static List<string> Listed(HttpResponseMessage response, string header) =>
        [.. response.Headers.GetValues(header).SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)),];

    private static ChannelReader<JsonElement> Listen(HubConnection connection, string method)
    {
        Channel<JsonElement> received = Channel.CreateUnbounded<JsonElement>();
        connection.On<JsonElement>(method, payload =>
        {
            received.Writer.TryWrite(payload);
        });
        return received.Reader;
    }

    private static void AssertFields(JsonElement payload, params string[] fields) =>
        Assert.Equal(
            fields.Order(StringComparer.Ordinal),
            payload.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
        );

    // Serializes as the server does, checks the bytes, parses them back, and returns their length.
    private static int RoundTrip(IHubProtocol protocol, HubMessage message, object payload, string[] personal)
    {
        ReadOnlyMemory<byte> bytes = protocol.GetMessageBytes(message);
        string text = Encoding.UTF8.GetString(bytes.Span);
        foreach (string value in personal)
        {
            Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
        }

        ReadOnlySequence<byte> input = new(bytes);
        Assert.True(
            protocol.TryParseMessage(
                ref input,
                new SingleTypeInvocationBinder(payload.GetType()),
                out HubMessage? parsed
            )
        );
        object? copy = parsed is StreamItemMessage item
            ? item.Item
            : Assert.IsType<InvocationMessage>(parsed).Arguments[0];
        Assert.NotNull(copy);
        Assert.Equal(
            JsonSerializer.Serialize(payload, payload.GetType()),
            JsonSerializer.Serialize(copy, copy.GetType())
        );
        return bytes.Length;
    }
}
