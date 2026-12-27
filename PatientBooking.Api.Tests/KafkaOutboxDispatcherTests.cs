using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

[Collection(KafkaCollection.Name)]
public sealed class KafkaOutboxDispatcherTests(KafkaTestFixture fixture)
{
    private const string TraceId = "0af7651916cd43dd8448eb211c80319c";

    private static readonly TimeProvider Clock = TimeProvider.System;

    [Fact]
    public async Task ExecuteAsync_StagedEvent_ArrivesKeyedByClinicWithCloudEventsHeaders()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        OutboxMessage traced = NewRow(41, traceParent: $"00-{TraceId}-b7ad6b7169203331-01");
        OutboxMessage untraced = NewRow(41);
        await SeedAsync([traced, untraced], ct);

        await RunUntilDispatchedAsync([traced.Id, untraced.Id], ct);
        // Other classes publish to this topic without headers.
        BookingEventStream shared = new(fixture.BootstrapServers, BookingEventTypes.Topic, "headerless");
        await shared.ProduceAsync([BookingEvents.Created(41, Clock.GetUtcNow())], ct);

        IReadOnlyList<ConsumeResult<string, byte[]>> records = fixture.ReadTopic();
        ConsumeResult<string, byte[]> record = Assert.Single(records, r => IdOf(r) == traced.Id.ToString());
        Assert.Equal("41", record.Message.Key);
        Assert.Equal(traced.Payload, Encoding.UTF8.GetString(record.Message.Value));
        Assert.Equal("1.0", Header(record, "ce_specversion"));
        Assert.Equal(BookingEventTypes.CheckedIn, Header(record, "ce_type"));
        Assert.Equal("/patientbooking/bookings", Header(record, "ce_source"));
        Assert.Equal("application/json", Header(record, "content-type"));
        Assert.Contains(TraceId, Header(record, "traceparent"), StringComparison.Ordinal);
        Assert.True(
            DateTimeOffset.TryParse(Header(record, "ce_time"), CultureInfo.InvariantCulture, out DateTimeOffset time)
        );
        Assert.InRange(time - traced.CreatedAtUtc, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(1));

        ConsumeResult<string, byte[]> bare = Assert.Single(records, r => IdOf(r) == untraced.Id.ToString());
        // Another test's listener can start a new trace here, so only the other row's trace is ruled out.
        Assert.False(
            bare.Message.Headers.TryGetLastBytes("traceparent", out byte[] own)
                && Encoding.UTF8.GetString(own).Contains(TraceId, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ExecuteAsync_BrokerDownThenBack_DeliversEveryRowWithoutCountingAttempts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<KafkaOutboxDispatcher>();
        var wakeUp = provider.GetRequiredService<IOutboxWakeUp>();
        await dispatcher.StartAsync(ct);
        try
        {
            // Connects the producer, so the outage hits a live connection.
            OutboxMessage first = NewRow(42);
            await SeedAsync([first], ct);
            wakeUp.NotifyKafka();
            Assert.True(await WaitForDispatchAsync([first.Id], ct), "The first row was not dispatched.");

            OutboxMessage[] rows = [.. Enumerable.Range(0, 30).Select(_ => NewRow(42))];
            Guid[] ids = [.. rows.Select(m => m.Id)];
            await fixture.StopBrokerAsync(ct);
            try
            {
                await SeedAsync(rows, ct);
                wakeUp.NotifyKafka();

                Assert.True(
                    await WaitUntilAsync(() => AnyAsync(ids, m => m.LastError != null, ct), ct),
                    "The outage was never recorded on a row."
                );
                Assert.False(await AnyAsync(ids, m => m.DispatchedAtUtc != null || m.DispatchAttempts > 0, ct));
            }
            finally
            {
                await fixture.StartBrokerAsync(CancellationToken.None);
            }

            Assert.True(await WaitForDispatchAsync(ids, ct), "Rows were not dispatched after the broker returned.");
            // Every successful send counts one attempt, so more would mean the outage was counted.
            Assert.False(await AnyAsync(ids, m => m.DispatchAttempts != 1, ct));
            Assert.Empty(ids.Select(id => id.ToString()).Except(fixture.ReadTopic().Select(IdOf)));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BadRowsAmongGoodOnes_CountsOnlyTheBadAndDeliversTheRest()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        OutboxMessage unreadable = NewRow(43, payload: "{\"eventId\":");
        OutboxMessage mismatched = NewRow(43, payload: NewRow(43).Payload);
        // Valid JSON past the producer's 1 MB record limit.
        Guid largeId = Guid.CreateVersion7();
        OutboxMessage tooLarge = NewRow(43, id: largeId, payload: PayloadFor(largeId, 43) + new string(' ', 1_100_000));
        // Well-formed, but every consumer would skip it.
        BookingEvent withoutFee = BookingEvents.Completed(43, Clock.GetUtcNow(), 95m) with { FeeTotal = null };
        OutboxMessage unusable = NewRow(
            43,
            id: withoutFee.EventId,
            payload: JsonSerializer.Serialize(withoutFee, BookingEventJsonContext.Default.BookingEvent)
        );
        OutboxMessage exhausted = NewRow(43, payload: "{}");
        // One refusal short of the quarantine cap of 20.
        for (int i = 0; i < 19; i++)
        {
            exhausted.RecordDispatchFailure("seeded", Clock.GetUtcNow().AddMinutes(-1));
        }

        OutboxMessage[] good = [NewRow(43), NewRow(43)];
        Guid[] badIds = [unreadable.Id, mismatched.Id, unusable.Id, tooLarge.Id, exhausted.Id];
        await SeedAsync([unreadable, mismatched, unusable, tooLarge, exhausted, .. good], ct);

        try
        {
            await RunUntilDispatchedAsync([.. good.Select(m => m.Id)], ct);

            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            Dictionary<Guid, OutboxMessage> stored = await db
                .OutboxMessages
                .AsNoTracking()
                .Where(m => badIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, ct);
            Assert.All(stored.Values, m => Assert.Null(m.DispatchedAtUtc));
            Assert.Equal("UnreadablePayload", stored[unreadable.Id].LastError);
            Assert.Equal("UnreadablePayload", stored[mismatched.Id].LastError);
            Assert.Equal("UnreadablePayload", stored[unusable.Id].LastError);
            Assert.Equal(nameof(ErrorCode.MsgSizeTooLarge), stored[tooLarge.Id].LastError);
            Assert.All([unreadable, mismatched, unusable, tooLarge], m => Assert.True(stored[m.Id].DispatchAttempts >= 1));
            Assert.Equal(20, stored[exhausted.Id].DispatchAttempts);
            Assert.True(
                stored[exhausted.Id].NextAttemptAtUtc > Clock.GetUtcNow().AddYears(100),
                "The exhausted row was not quarantined."
            );
            Assert.Empty(badIds.Select(id => id.ToString()).Intersect(fixture.ReadTopic().Select(IdOf)));
        }
        finally
        {
            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            await db.OutboxMessages.Where(m => badIds.Contains(m.Id)).ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StopAsync_SendsInFlight_EndsPromptlyAndLeavesTheRowsPending()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<KafkaOutboxDispatcher>();
        await dispatcher.StartAsync(ct);
        OutboxMessage first = NewRow(44);
        OutboxMessage[] rows = [.. Enumerable.Range(0, 5).Select(_ => NewRow(44))];
        Guid[] ids = [.. rows.Select(m => m.Id)];
        await SeedAsync([first], ct);
        Assert.True(await WaitForDispatchAsync([first.Id], ct), "The first row was not dispatched.");

        await fixture.StopBrokerAsync(ct);
        try
        {
            await SeedAsync(rows, ct);
            provider.GetRequiredService<IOutboxWakeUp>().NotifyKafka();
            Assert.True(await WaitUntilAsync(() => WereClaimedAsync(ids, ct), ct), "The batch was never claimed.");

            long start = Clock.GetTimestamp();
            await dispatcher.StopAsync(CancellationToken.None);

            // The message timeout alone is 10 seconds, so the stop did not wait for it.
            Assert.InRange(Clock.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(8));
            Assert.False(await AreLockedAsync(ids, ct));
            Assert.False(await AnyAsync(ids, m => m.DispatchedAtUtc != null || m.DispatchAttempts > 0, ct));
        }
        finally
        {
            await fixture.StartBrokerAsync(CancellationToken.None);
        }

        await RunUntilDispatchedAsync(ids, ct);
    }

    private static string Header(ConsumeResult<string, byte[]> record, string name) =>
        Encoding.UTF8.GetString(record.Message.Headers.GetLastBytes(name));

    private static string IdOf(ConsumeResult<string, byte[]> record) =>
        record.Message.Headers.TryGetLastBytes("ce_id", out byte[] id) ? Encoding.UTF8.GetString(id) : string.Empty;

    private static string PayloadFor(Guid id, int clinicId) =>
        JsonSerializer.Serialize(
            new BookingEvent(
                id,
                BookingEventTypes.CheckedIn,
                1,
                Clock.GetUtcNow(),
                clinicId,
                1,
                BookingStatus.CheckedIn,
                BookingStatus.Scheduled
            ),
            BookingEventJsonContext.Default.BookingEvent
        );

    private static OutboxMessage NewRow(
        int clinicId,
        Guid? id = null,
        string? payload = null,
        string? traceParent = null
    )
    {
        Guid rowId = id ?? Guid.CreateVersion7();
        return new OutboxMessage
        {
            Id = rowId,
            Transport = OutboxTransport.Kafka,
            Destination = BookingEventTypes.Topic,
            MessageKey = clinicId.ToString(CultureInfo.InvariantCulture),
            EventType = BookingEventTypes.CheckedIn,
            Payload = payload ?? PayloadFor(rowId, clinicId),
            TraceParent = traceParent,
            CreatedAtUtc = Clock.GetUtcNow(),
        };
    }

    private async Task SeedAsync(OutboxMessage[] rows, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        db.OutboxMessages.AddRange(rows);
        await db.SaveChangesAsync(ct);
    }

    private async Task RunUntilDispatchedAsync(Guid[] ids, CancellationToken ct)
    {
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<KafkaOutboxDispatcher>();
        await dispatcher.StartAsync(ct);
        try
        {
            Assert.True(await WaitForDispatchAsync(ids, ct), "The rows were not dispatched.");
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    private Task<bool> WaitForDispatchAsync(Guid[] ids, CancellationToken ct) =>
        WaitUntilAsync(async () => !await AnyAsync(ids, m => m.DispatchedAtUtc == null, ct), ct);

    private async Task<bool> AnyAsync(
        Guid[] ids,
        Expression<Func<OutboxMessage, bool>> predicate,
        CancellationToken ct
    )
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.OutboxMessages.Where(m => ids.Contains(m.Id)).AnyAsync(predicate, ct);
    }

    // True once every row was locked. A new row has xmax 0. Reading it takes no lock, so the claim is not disturbed.
    private async Task<bool> WereClaimedAsync(Guid[] ids, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        int claimed = await db
            .Database
            .SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM "OutboxMessages"
                WHERE "Id" = ANY({ids}) AND xmax::text <> '0'
                """
            )
            .SingleAsync(ct);
        return claimed == ids.Length;
    }

    // True while another transaction holds every row. The probe locks free rows itself, so never poll with it.
    private async Task<bool> AreLockedAsync(Guid[] ids, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        List<Guid> free = await db
            .Database
            .SqlQuery<Guid>(
                $"""SELECT "Id" AS "Value" FROM "OutboxMessages" WHERE "Id" = ANY({ids}) FOR UPDATE SKIP LOCKED"""
            )
            .ToListAsync(ct);
        return free.Count == 0;
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        long start = Clock.GetTimestamp();
        while (Clock.GetElapsedTime(start) < TimeSpan.FromSeconds(60))
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Clock, ct);
        }

        return false;
    }
}
