using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Realtime.Contracts;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Who receives what, and how long a connection may keep receiving it.
[Collection(SignalRClinicOpsCollection.Name)]
public sealed class SignalRClinicOpsAccessTests(SignalRClinicOpsFixture fixture)
{
    // Long enough that a slow machine still connects before the token expires.
    private static readonly TimeSpan ShortLifetime = TimeSpan.FromSeconds(8);
    private static readonly Uri Sessions = new("/api/Auth/sessions", UriKind.Relative);

    [Fact]
    public async Task Employee_ReceivesOwnClinicEventsOnly()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicA, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await ConnectAsync(fixture.HostA, employee, ct);

        // B first: events leave in order, so anything of B's would arrive before A's marker.
        await SignalRClinicOpsFixture.BookAsync(patient, clinicB, 9, ct);
        int bookingA = await SignalRClinicOpsFixture.BookAsync(patient, clinicA, 10, ct);
        IReadOnlyList<object> seen = await probe.ReadUntilBookingAsync(bookingA, ct);

        BookingStateChangedEvent only = Assert.IsType<BookingStateChangedEvent>(Assert.Single(seen));
        Assert.Equal(clinicA, only.ClinicId);
    }

    [Fact]
    public async Task Admin_ConnectedBeforeAClinicExists_ReceivesItsEvents()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignalRAccount admin = await fixture.CreateAdminAsync(ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await ConnectAsync(fixture.HostA, admin, ct);

        int clinicId = await fixture.CreateClinicAsync(ct);
        int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);

        await probe.ReadUntilBookingAsync(bookingId, ct);
        await probe.NextAsync<ClinicBoardUpdatedEvent>(e => e.ClinicId == clinicId, ct);
    }

    [Fact]
    public async Task QueuePosition_ReachesItsPatientAndNoOtherPatient()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount first = await fixture.CreatePatientAsync(ct);
        SignalRAccount second = await fixture.CreatePatientAsync(ct);
        await using HubProbe firstProbe = await ConnectAsync(fixture.HostA, first, ct);
        await using HubProbe secondProbe = await ConnectAsync(fixture.HostA, second, ct);
        SignalRAccount admin = await fixture.CreateAdminAsync(ct);
        await using HubProbe staffProbe = await ConnectAsync(fixture.HostA, employee, ct);
        await using HubProbe adminProbe = await ConnectAsync(fixture.HostA, admin, ct);

        int firstBooking = await SignalRClinicOpsFixture.BookAsync(first, clinicId, 9, ct);
        await SignalRClinicOpsFixture.CheckInAsync(employee, clinicId, firstBooking, ct);
        QueuePositionUpdatedEvent position = await firstProbe.NextAsync<QueuePositionUpdatedEvent>(_ => true, ct);
        int secondBooking = await SignalRClinicOpsFixture.BookAsync(second, clinicId, 10, ct);
        IReadOnlyList<object> seenBySecond = await secondProbe.ReadUntilBookingAsync(secondBooking, ct);

        IReadOnlyList<object> seenByStaff = await staffProbe.ReadUntilBookingAsync(secondBooking, ct);
        IReadOnlyList<object> seenByAdmin = await adminProbe.ReadUntilBookingAsync(secondBooking, ct);

        Assert.Equal(firstBooking, position.BookingId);
        Assert.Equal(1, position.Position);
        Assert.Single(seenBySecond);
        Assert.DoesNotContain(seenByStaff, item => item is QueuePositionUpdatedEvent);
        Assert.DoesNotContain(seenByAdmin, item => item is QueuePositionUpdatedEvent);
    }

    [Fact]
    public async Task AdminWhoIsAlsoAnEmployee_ReceivesEachEventOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            db.Admins.Add(new Admin { UserId = employee.UserId, CreatedAtUtc = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(ct);
        }

        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await ConnectAsync(fixture.HostA, employee, ct);

        int first = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);
        int second = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 10, ct);
        // Events leave in order, so every copy for the first two arrives before this one.
        int marker = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 11, ct);
        IReadOnlyList<object> seen = await probe.ReadUntilBookingAsync(marker, ct);

        Assert.Single(seen.OfType<BookingStateChangedEvent>(), e => e.BookingId == first);
        Assert.Single(seen.OfType<BookingStateChangedEvent>(), e => e.BookingId == second);
        Assert.Equal(2, seen.OfType<ClinicBoardUpdatedEvent>().Count(e => e.ClinicId == clinicId));
    }

    [Fact]
    public async Task StreamClinicBoard_CalledByAPatient_IsForbidden()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await ConnectAsync(fixture.HostA, patient, ct);

        HubException failure = await Assert.ThrowsAsync<HubException>(
            () => probe.WatchBoardAsync(clinicId, SignalRClinicOpsFixture.Date, ct)
        );

        Assert.Contains("Forbidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShortLivedToken_WithAuthenticationRefresh_StaysConnectedPastExpiry()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, _) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(
                fixture.HostA,
                () => fixture.MintToken(employee.UserId, ShortLifetime)
            ).WithAuthenticationRefresh(_ =>
            { }),
            ct
        );
        int refreshes = 0;
        probe.Connection.AuthenticationRefreshed += _ =>
        {
            Interlocked.Increment(ref refreshes);
            return Task.CompletedTask;
        };
        string? connectionId = probe.Connection.ConnectionId;

        // Real expiry is what is under test, so this waits past the first token's lifetime.
        await Task.Delay(ShortLifetime + TimeSpan.FromSeconds(3), ct);
        int bookingId = await SignalRClinicOpsFixture.BookAsync(patient, clinicId, 9, ct);

        await probe.ReadUntilBookingAsync(bookingId, ct);
        Assert.False(probe.Closed.IsCompleted);
        Assert.True(Volatile.Read(ref refreshes) > 0, "The connection was never refreshed.");
        Assert.Equal(connectionId, probe.Connection.ConnectionId);
    }

    [Fact]
    public async Task ShortLivedToken_WithoutRefresh_ClosesTheConnectionAtExpiry()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        DateTimeOffset minted = DateTimeOffset.UtcNow;
        string token = fixture.MintToken(patient.UserId, ShortLifetime);
        DateTime expires = new JsonWebTokenHandler().ReadJsonWebToken(token).ValidTo;
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => token).WithAuthenticationRefresh(
                options => options.EnableAutoRefresh = false
            ),
            ct
        );

        await probe.Closed.WaitAsync(ShortLifetime + HubProbe.Timeout, ct);
        DateTimeOffset closedAt = DateTimeOffset.UtcNow;

        // The exp claim is whole seconds, so it can fall up to a second early.
        Assert.True(closedAt - minted >= ShortLifetime - TimeSpan.FromSeconds(1));
        Assert.True(
            closedAt.UtcDateTime >= expires,
            $"Closed at {closedAt:O}, before the token expired at {expires:O}."
        );
    }

    [Fact]
    public async Task Refresh_AfterClinicReassignment_CancelsTheStreamAndMovesTheGroup()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, int employeeId) = await fixture.CreateEmployeeAsync(clinicA, ct);
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => employee.Token).WithAuthenticationRefresh(
                options => options.EnableAutoRefresh = false
            ),
            ct
        );
        (ChannelReader<ClinicBoardSnapshotDto> stream, _) = await probe.WatchBoardAsync(
            clinicA,
            SignalRClinicOpsFixture.Date,
            ct
        );

        // Straight to the database, so no revoke closes the connection first.
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db
                .Employees
                .Where(e => e.Id == employeeId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.ClinicId, clinicB), ct);
        }

        await probe.Connection.RefreshAuthenticationAsync(ct);
        HubException failure = await Assert.ThrowsAsync<HubException>(() => HubProbe.DrainAsync(stream, ct));
        await SignalRClinicOpsFixture.BookAsync(patient, clinicA, 9, ct);
        int bookingB = await SignalRClinicOpsFixture.BookAsync(patient, clinicB, 10, ct);
        IReadOnlyList<object> seen = await probe.ReadUntilBookingAsync(bookingB, ct);

        Assert.Contains("Forbidden", failure.Message, StringComparison.Ordinal);
        Assert.Single(seen);
        Assert.False(probe.Closed.IsCompleted);
    }

    [Fact]
    public async Task Refresh_WithAnotherUsersToken_KeepsTheOriginalIdentity()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        SignalRAccount owner = await fixture.CreatePatientAsync(ct);
        SignalRAccount other = await fixture.CreatePatientAsync(ct);
        string token = owner.Token;
        await using HubProbe probe = await HubProbe.StartAsync(
            SignalRClinicOpsFixture.HubBuilder(fixture.HostA, () => token).WithAuthenticationRefresh(
                options => options.EnableAutoRefresh = false
            ),
            ct
        );

        // The owner's own token is accepted, so the refusal below is about identity.
        await probe.Connection.RefreshAuthenticationAsync(ct);
        token = other.Token;
        Exception? refused = await Record.ExceptionAsync(() => probe.Connection.RefreshAuthenticationAsync(ct));
        await SignalRClinicOpsFixture.BookAsync(other, clinicId, 9, ct);
        int ownBooking = await SignalRClinicOpsFixture.BookAsync(owner, clinicId, 10, ct);
        IReadOnlyList<object> seen = await probe.ReadUntilBookingAsync(ownBooking, ct);

        Assert.NotNull(refused);
        HttpRequestException rejection = Assert.IsType<HttpRequestException>(refused);
        Assert.Equal(HttpStatusCode.Forbidden, rejection.StatusCode);
        Assert.Single(seen);
    }

    [Theory]
    [InlineData("DeleteEmployee", false)]
    [InlineData("DeleteEmployee", true)]
    [InlineData("DeleteUser", false)]
    [InlineData("DeleteUser", true)]
    [InlineData("DeleteAccount", false)]
    [InlineData("DeleteAccount", true)]
    [InlineData("RevokeSession", false)]
    [InlineData("RevokeSession", true)]
    [InlineData("UpdateEmployee", false)]
    [InlineData("UpdateEmployee", true)]
    public async Task Revocation_ClosesTheLiveConnectionAndItsStream(string action, bool crossInstance)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (SignalRAccount employee, int employeeId) = await fixture.CreateEmployeeAsync(clinicId, ct);
        SignalRAccount admin = await fixture.CreateAdminAsync(ct);
        await using HubProbe probe = await ConnectAsync(crossInstance ? fixture.HostB : fixture.HostA, employee, ct);
        (ChannelReader<ClinicBoardSnapshotDto> stream, _) = await probe.WatchBoardAsync(
            clinicId,
            SignalRClinicOpsFixture.Date,
            ct
        );

        // Every action is served by the primary host.
        await RevokeAsync(action, admin, employee, employeeId, otherClinicId, ct);

        await probe.Closed.WaitAsync(HubProbe.Timeout, ct);
        await Record.ExceptionAsync(() => HubProbe.DrainAsync(stream, ct));
        Assert.True(stream.Completion.IsCompleted);

        // Deleted accounts cannot reconnect. The others show the server let go by filling the whole per-user cap.
        if (action is "RevokeSession" or "UpdateEmployee")
        {
            await AssertCapIsFreeAsync(crossInstance ? fixture.HostB : fixture.HostA, employee, ct);
        }
    }

    [Fact]
    public async Task LockedOutUserWithALiveToken_CannotConnectToTheHubButCanStillCallRest()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        SignalRAccount patient = await fixture.CreatePatientAsync(ct);
        await using (AsyncServiceScope scope = fixture.HostA.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await users.FindByIdAsync(patient.UserId))!;
            IdentityResult locked = await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5));
            Assert.True(locked.Succeeded);
        }

        await using HubConnection connection = SignalRClinicOpsFixture.HubBuilder(
            fixture.HostA,
            () => patient.Token
        ).Build();

        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync(ct));
        using HttpResponseMessage rest = await patient.Client.GetAsync(Sessions, ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, rest.StatusCode);
    }

    // Five is the per-user cap, so a connection the server still held would leave room for only four.
    private static async Task AssertCapIsFreeAsync(SignalRHost host, SignalRAccount account, CancellationToken ct)
    {
        List<HubProbe> probes = [];
        try
        {
            for (int index = 0; index < 5; index++)
            {
                probes.Add(
                    await HubProbe.StartWhenAcceptedAsync(
                        () => SignalRClinicOpsFixture.HubBuilder(host, () => account.Token),
                        ct
                    )
                );
            }

            Assert.All(probes, probe => Assert.Equal(HubConnectionState.Connected, probe.Connection.State));
        }
        finally
        {
            foreach (HubProbe probe in probes)
            {
                await probe.DisposeAsync();
            }
        }
    }

    private static Task<HubProbe> ConnectAsync(SignalRHost host, SignalRAccount account, CancellationToken ct) =>
        HubProbe.StartAsync(SignalRClinicOpsFixture.HubBuilder(host, () => account.Token), ct);

    private static async Task RevokeAsync(
        string action,
        SignalRAccount admin,
        SignalRAccount target,
        int employeeId,
        int otherClinicId,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = action switch
        {
            "DeleteEmployee" => new(HttpMethod.Delete, new Uri($"/api/Employees/{employeeId}", UriKind.Relative)),
            "DeleteUser" => new(HttpMethod.Delete, new Uri($"/api/Auth/users/{target.UserId}", UriKind.Relative)),
            "DeleteAccount" =>
                new(HttpMethod.Delete, new Uri("/api/Auth/account", UriKind.Relative))
                {
                    Content = JsonContent.Create(new { password = "calm river lantern meadow" }),
                },
            "RevokeSession" =>
                new(
                    HttpMethod.Delete,
                    new Uri($"/api/Auth/sessions/{await FirstSessionIdAsync(target, ct)}", UriKind.Relative)
                ),
            "UpdateEmployee" =>
                new(HttpMethod.Put, new Uri($"/api/Employees/{employeeId}", UriKind.Relative))
                {
                    Content = JsonContent.Create(new { clinicId = otherClinicId }),
                },
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown revocation."),
        };
        HttpClient caller = action is "DeleteAccount" or "RevokeSession" ? target.Client : admin.Client;

        using HttpResponseMessage response = await caller.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<int> FirstSessionIdAsync(SignalRAccount account, CancellationToken ct)
    {
        JsonElement sessions = await account.Client.GetFromJsonAsync<JsonElement>(Sessions, ct);
        return sessions[0].GetProperty("id").GetInt32();
    }
}
