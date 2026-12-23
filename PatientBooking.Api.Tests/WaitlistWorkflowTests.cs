using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Realtime.Contracts;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The full waitlist loop: HTTP → outbox → RabbitMQ → matching worker → email, SignalR and the expiry queue.
[Collection(MessagingCollection.Name)]
public sealed class WaitlistWorkflowTests(MessagingTestFixture fixture) : IAsyncLifetime
{
    private const int SlotMinutes = 15;

    private static readonly TimeProvider Clock = TimeProvider.System;
    private static readonly DateTimeOffset SlotStart = SignalRClinicOpsFixture.Monday.AddHours(12);

    private WaitlistWorkflowHost host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetWorkflowQueuesAsync(CancellationToken.None);
        host = new WaitlistWorkflowHost(fixture);
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();

    [Fact]
    public async Task CancelBooking_BrokerStopped_CommitsBothMessagesAndDeliversThemOnRecovery()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount booker = await host.CreatePatientAsync(Ct);
        SignalRAccount waiter = await host.CreatePatientAsync(Ct);
        int bookingId = await BookAsync(booker, clinicId);
        int entryId = await JoinAsync(waiter, clinicId);
        Assert.True(
            await WaitUntilAsync(async () => await fixture.GetEmailCountAsync(booker.Email, Ct) == 1),
            "The confirmation email never arrived."
        );

        await fixture.StopBrokerAsync(Ct);
        try
        {
            await CancelAsync(booker, bookingId);

            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            string key = clinicId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            OutboxMessage slotOpened = await db.OutboxMessages.AsNoTracking().SingleAsync(
                m => m.EventType == WorkflowRoutingKeys.SlotOpened && m.MessageKey == key,
                Ct
            );
            Assert.Null(slotOpened.DispatchedAtUtc);
            Assert.Equal(1, await db.EmailOutboxMessages.CountAsync(m => m.Kind == "BookingCancellation" && m.Recipient == booker.Email, Ct));
            Assert.Equal(WaitlistStatus.Waiting, await StatusAsync(entryId));
        }
        finally
        {
            await fixture.StartBrokerAsync(CancellationToken.None);
        }

        Assert.True(
            await WaitUntilAsync(async () => await fixture.GetEmailCountAsync(booker.Email, Ct) == 2),
            "The cancellation email was not delivered after the broker came back."
        );
        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(entryId) != WaitlistStatus.Waiting),
            "The freed slot was not offered after the broker came back."
        );
    }

    [Fact]
    public async Task CancelBooking_TwoPatientsWaiting_OffersOldestAndAcceptBooksTheSlot()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount booker = await host.CreatePatientAsync(Ct);
        SignalRAccount first = await host.CreatePatientAsync(Ct);
        SignalRAccount second = await host.CreatePatientAsync(Ct);
        int bookingId = await BookAsync(booker, clinicId);
        int firstEntry = await JoinAsync(first, clinicId);
        int secondEntry = await JoinAsync(second, clinicId);
        await using HubProbe probe = await ConnectAsync(first);

        // Warms the accept path, because the real offer lives only 1.5 seconds.
        using (HttpResponseMessage missing = await AcceptAsync(first, int.MaxValue))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        await CancelAsync(booker, bookingId);
        WaitlistOfferReceivedEvent offer = await probe.NextAsync<WaitlistOfferReceivedEvent>(
            e => e.WaitlistEntryId == firstEntry,
            Ct
        );
        using HttpResponseMessage accepted = await AcceptAsync(first, firstEntry);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(clinicId, offer.ClinicId);
        Assert.Equal(SlotStart, offer.SlotStartUtc);
        Assert.Equal(SlotStart.AddMinutes(SlotMinutes), offer.SlotEndUtc);

        // The expiry message still arrives, and must be dropped as stale.
        await Task.Delay(MessagingTestFixture.OfferTtl * 2, Clock, Ct);
        Assert.Equal(WaitlistStatus.Claimed, await StatusAsync(firstEntry));
        Assert.Equal(WaitlistStatus.Waiting, await StatusAsync(secondEntry));
        Assert.Equal([first.UserId], await ActiveBookingOwnersAsync(clinicId));
    }

    [Fact]
    public async Task Offer_Ignored_ExpiresAndCascadesToTheNextPatient()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount booker = await host.CreatePatientAsync(Ct);
        SignalRAccount first = await host.CreatePatientAsync(Ct);
        SignalRAccount second = await host.CreatePatientAsync(Ct);
        int bookingId = await BookAsync(booker, clinicId);
        int firstEntry = await JoinAsync(first, clinicId);
        int secondEntry = await JoinAsync(second, clinicId);

        // More patients keep an offer live past the email dispatcher's 5 s poll, so one email is delivered.
        List<SignalRAccount> queue = [first, second];
        for (int i = 0; i < 6; i++)
        {
            SignalRAccount later = await host.CreatePatientAsync(Ct);
            await JoinAsync(later, clinicId);
            queue.Add(later);
        }

        await using HubProbe probe = await ConnectAsync(second);

        await CancelAsync(booker, bookingId);
        WaitlistOfferReceivedEvent offer = await probe.NextAsync<WaitlistOfferReceivedEvent>(_ => true, Ct);

        Assert.Equal(secondEntry, offer.WaitlistEntryId);
        Assert.Equal(WaitlistStatus.Expired, await StatusAsync(firstEntry));
        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(secondEntry) == WaitlistStatus.Expired),
            "The second offer never expired."
        );

        // An offer email is dropped once its offer is over, so the staged row is the reliable evidence.
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Assert.Equal(
            1,
            await db.EmailOutboxMessages.CountAsync(m => m.Kind == "WaitlistOffer" && m.Recipient == second.Email, Ct)
        );
        Assert.True(
            await WaitUntilAsync(async () =>
            {
                foreach (SignalRAccount patient in queue)
                {
                    if (await fixture.GetEmailCountAsync(patient.Email, Ct) > 0)
                    {
                        return true;
                    }
                }

                return false;
            }),
            "No offer email was delivered."
        );
    }

    [Fact]
    public async Task SlotOpened_DuplicatesInParallel_NeverLeaveTwoLiveOffers()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount first = await host.CreatePatientAsync(Ct);
        SignalRAccount second = await host.CreatePatientAsync(Ct);
        int firstEntry = await JoinAsync(first, clinicId);
        int secondEntry = await JoinAsync(second, clinicId);
        string repeatedId = Guid.NewGuid().ToString();
        string[] messageIds = [repeatedId, repeatedId, Guid.NewGuid().ToString(), Guid.NewGuid().ToString()];

        await Task.WhenAll(messageIds.Select(id => PublishSlotOpenedAsync(id, clinicId)));

        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(secondEntry) == WaitlistStatus.Expired),
            "The cascade did not reach the second patient."
        );
        List<(int EntryId, DateTimeOffset MadeAt, DateTimeOffset ExpiresAt)> offers = await OffersAsync(
            firstEntry,
            secondEntry
        );
        Assert.Equal([firstEntry, secondEntry], offers.Select(o => o.EntryId));
        Assert.True(offers[1].MadeAt >= offers[0].ExpiresAt, "Two offers for one slot were live together.");
    }

    [Fact]
    public async Task Accept_RacingExpiry_EndsAsExactlyOneOutcome()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount patient = await host.CreatePatientAsync(Ct);
        int entryId = await JoinAsync(patient, clinicId);
        await using HubProbe probe = await ConnectAsync(patient);
        using (HttpResponseMessage missing = await AcceptAsync(patient, int.MaxValue))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        await PublishSlotOpenedAsync(Guid.NewGuid().ToString(), clinicId);
        await probe.NextAsync<WaitlistOfferReceivedEvent>(e => e.WaitlistEntryId == entryId, Ct);

        // Holding the row makes both sides read a live offer first and then meet at the write.
        await using NpgsqlConnection connection = await fixture.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);
        await LockEntryAsync(connection, entryId);
        Task<HttpResponseMessage> accept = AcceptAsync(patient, entryId);
        Assert.True(await WaitUntilAsync(async () => await BlockedSessionsAsync() == 1), "The accept never blocked.");
        Assert.True(await WaitUntilAsync(async () => await BlockedSessionsAsync() == 2), "The expiry never blocked.");
        await transaction.RollbackAsync(Ct);
        using HttpResponseMessage response = await accept;

        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(entryId) != WaitlistStatus.Offered),
            "The offer was never settled."
        );

        // Leaves time for the losing side's retry, which must not change the result.
        await Task.Delay(MessagingTestFixture.OfferTtl * 2, Clock, Ct);
        WaitlistStatus status = await StatusAsync(entryId);
        List<string> owners = await ActiveBookingOwnersAsync(clinicId);
        if (response.IsSuccessStatusCode)
        {
            Assert.Equal(WaitlistStatus.Claimed, status);
            Assert.Equal([patient.UserId], owners);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(WaitlistStatus.Expired, status);
            Assert.Empty(owners);
        }
    }

    [Fact]
    public async Task Leave_RacingOffer_StillReachesTheNextPatient()
    {
        SignalRAccount first = await host.CreatePatientAsync(Ct);
        SignalRAccount second = await host.CreatePatientAsync(Ct);

        for (int round = 0; round < 5; round++)
        {
            int clinicId = await host.CreateClinicAsync(Ct);
            int firstEntry = await JoinAsync(first, clinicId);
            int secondEntry = await JoinAsync(second, clinicId);

            Task publish = PublishSlotOpenedAsync(Guid.NewGuid().ToString(), clinicId);
            using HttpResponseMessage left = await first.Client.DeleteAsync(
                new Uri($"/api/waitlist/{firstEntry}", UriKind.Relative),
                Ct
            );
            await publish;

            Assert.Contains(left.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict });
            Assert.True(
                await WaitUntilAsync(
                    async () => await StatusAsync(secondEntry) is WaitlistStatus.Offered or WaitlistStatus.Expired
                ),
                "The next patient never got the slot."
            );
            Assert.Equal(
                left.StatusCode == HttpStatusCode.NoContent ? WaitlistStatus.Cancelled : WaitlistStatus.Expired,
                await StatusAsync(firstEntry)
            );
        }
    }

    [Fact]
    public async Task MalformedMessages_GoToTheFailedQueueAndTheWorkerKeepsRunning()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount patient = await host.CreatePatientAsync(Ct);
        int entryId = await JoinAsync(patient, clinicId);
        const string invalidSlot =
            """{"clinicId":0,"slotStartUtc":"2030-01-01T10:00:00+00:00","slotEndUtc":"2030-01-01T09:00:00+00:00"}""";
        string marker = Guid.NewGuid().ToString("N");

        long start = Clock.GetTimestamp();
        await fixture.PublishRawWorkflowAsync(
            WorkflowRoutingKeys.SlotOpened,
            Guid.NewGuid().ToString(),
            $"not json {marker}",
            Ct
        );
        await fixture.PublishRawWorkflowAsync(
            WorkflowRoutingKeys.SlotOpened,
            Guid.NewGuid().ToString(),
            invalidSlot,
            Ct
        );
        await fixture.PublishRawWorkflowAsync(WorkflowRoutingKeys.OfferExpired, "not-a-guid", $"id {marker}", Ct);
        await fixture.PublishRawWorkflowAsync(WorkflowRoutingKeys.OfferExpired, messageId: null, $"none {marker}", Ct);

        List<string> failed = [];
        Assert.True(
            await WaitUntilAsync(async () =>
            {
                failed.AddRange(
                    (await fixture.DrainQueueAsync(WorkflowTopology.MatchingFailedQueueName, Ct)).Select(m => m.Body)
                );
                return failed.Count >= 4;
            }),
            "A malformed message never reached the failed queue."
        );
        Assert.Equal(
            new[] { $"id {marker}", $"none {marker}", $"not json {marker}", invalidSlot }.Order(StringComparer.Ordinal),
            failed.Order(StringComparer.Ordinal)
        );

        // Ten attempts with a one-second pause would take longer than this.
        Assert.True(Clock.GetElapsedTime(start) < TimeSpan.FromSeconds(8), "Malformed messages were retried.");
        await PublishSlotOpenedAsync(Guid.NewGuid().ToString(), clinicId);
        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(entryId) != WaitlistStatus.Waiting),
            "The worker stopped after the malformed messages."
        );
    }

    [Fact]
    public async Task SlotOpened_UnconfirmedPatient_OffersWithoutStagingEmail()
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount patient = await host.CreatePatientAsync(Ct);
        int entryId = await JoinAsync(patient, clinicId);
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db
                .Users
                .Where(u => u.Id == patient.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, false), Ct);
        }

        await PublishSlotOpenedAsync(Guid.NewGuid().ToString(), clinicId);

        Assert.True(
            await WaitUntilAsync(async () => await StatusAsync(entryId) != WaitlistStatus.Waiting),
            "The slot was never offered."
        );
        await using PatientBookingDbContext check = fixture.CreateRawDbContext();
        Assert.False(
            await check.EmailOutboxMessages.AnyAsync(m => m.Kind == "WaitlistOffer" && m.Recipient == patient.Email, Ct)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlotOpened_SlotAlreadyBookedOrOffered_LeavesPatientWaiting(bool offered)
    {
        int clinicId = await host.CreateClinicAsync(Ct);
        SignalRAccount holder = await host.CreatePatientAsync(Ct);
        SignalRAccount waiter = await host.CreatePatientAsync(Ct);
        if (offered)
        {
            int holderEntry = await JoinAsync(holder, clinicId);
            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            WaitlistEntry entry = await db.WaitlistEntries.SingleAsync(e => e.Id == holderEntry, Ct);
            DateTimeOffset now = Clock.GetUtcNow();
            Assert.IsType<Common.Results.Success>(entry.OfferSlot(SlotStart, now.AddMinutes(15), now).Value);
            await db.SaveChangesAsync(Ct);
        }
        else
        {
            await BookAsync(holder, clinicId);
        }

        int entryId = await JoinAsync(waiter, clinicId);
        var messageId = Guid.NewGuid();
        await PublishSlotOpenedAsync(messageId.ToString(), clinicId);

        // The inbox row commits with the matching decision, so the decision is final once it shows.
        Assert.True(
            await WaitUntilAsync(async () =>
            {
                await using PatientBookingDbContext db = fixture.CreateRawDbContext();
                return await db.InboxMessageConsumers.AnyAsync(m => m.MessageId == messageId, Ct);
            }),
            "The message was never processed."
        );
        Assert.Equal(WaitlistStatus.Waiting, await StatusAsync(entryId));
    }

    private static async Task<int> BookAsync(SignalRAccount patient, int clinicId)
    {
        using HttpResponseMessage response = await SignalRClinicOpsFixture.PostBookingAsync(
            patient.Client,
            clinicId,
            SlotStart,
            Ct
        );
        response.EnsureSuccessStatusCode();
        return await ReadIdAsync(response);
    }

    private static async Task CancelAsync(SignalRAccount patient, int bookingId)
    {
        using HttpResponseMessage response = await patient.Client.DeleteAsync(
            new Uri($"/api/Booking/{bookingId}", UriKind.Relative),
            Ct
        );
        response.EnsureSuccessStatusCode();
    }

    private static async Task<int> JoinAsync(SignalRAccount patient, int clinicId)
    {
        using HttpResponseMessage response = await patient.Client.PostAsJsonAsync(
            new Uri($"/api/clinic/{clinicId}/waitlist", UriKind.Relative),
            new JoinWaitlistDto { PreferredDateUtc = SignalRClinicOpsFixture.Date, DurationMinutes = SlotMinutes },
            Ct
        );
        response.EnsureSuccessStatusCode();
        return await ReadIdAsync(response);
    }

    private static Task<HttpResponseMessage> AcceptAsync(SignalRAccount patient, int entryId) =>
        patient.Client.PostAsync(new Uri($"/api/waitlist/{entryId}/accept", UriKind.Relative), content: null, Ct);

    private static async Task<int> ReadIdAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("id").GetInt32();
    }

    private Task<HubProbe> ConnectAsync(SignalRAccount patient) =>
        HubProbe.StartAsync(SignalRClinicOpsFixture.HubBuilder(host.Api, () => patient.Token), Ct);

    private Task PublishSlotOpenedAsync(string messageId, int clinicId) =>
        fixture.PublishRawWorkflowAsync(
            WorkflowRoutingKeys.SlotOpened,
            messageId,
            JsonSerializer.Serialize(
                new SlotOpened(clinicId, SlotStart, SlotStart.AddMinutes(SlotMinutes)),
                WorkflowJsonContext.Default.SlotOpened
            ),
            Ct
        );

    private async Task<WaitlistStatus> StatusAsync(int entryId)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.WaitlistEntries.Where(e => e.Id == entryId).Select(e => e.Status).SingleAsync(Ct);
    }

    private async Task<List<string>> ActiveBookingOwnersAsync(int clinicId)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .Bookings
            .Where(b => b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .Select(b => b.Patient!.UserId)
            .ToListAsync(Ct);
    }

    private async Task<List<(int EntryId, DateTimeOffset MadeAt, DateTimeOffset ExpiresAt)>> OffersAsync(
        params int[] entryIds
    )
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        List<OutboxMessage> rows = await db
            .OutboxMessages
            .AsNoTracking()
            .Where(m => m.EventType == WorkflowRoutingKeys.OfferMade)
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync(Ct);
        return
        [
            .. rows
                .Select(m => (
                    Offer: JsonSerializer.Deserialize(m.Payload, WorkflowJsonContext.Default.OfferExpiry)!,
                    m.CreatedAtUtc
                ))
                .Where(m => entryIds.Contains(m.Offer.WaitlistEntryId))
                .Select(m => (m.Offer.WaitlistEntryId, m.CreatedAtUtc, m.Offer.OfferExpiresAtUtc))
        ];
    }

    private static async Task LockEntryAsync(NpgsqlConnection connection, int entryId)
    {
        await using NpgsqlCommand command = new(
            """SELECT "Id" FROM "WaitlistEntries" WHERE "Id" = @id FOR UPDATE""",
            connection
        );
        command.Parameters.Add(new NpgsqlParameter<int>("id", entryId));
        Assert.Equal(entryId, await command.ExecuteScalarAsync(Ct));
    }

    private async Task<long> BlockedSessionsAsync()
    {
        await using NpgsqlCommand command = fixture.DataSource.CreateCommand(
            "SELECT count(DISTINCT pid) FROM pg_locks WHERE NOT granted"
        );
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition)
    {
        long start = Clock.GetTimestamp();
        while (Clock.GetElapsedTime(start) < TimeSpan.FromSeconds(60))
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Clock, Ct);
        }

        return false;
    }
}
