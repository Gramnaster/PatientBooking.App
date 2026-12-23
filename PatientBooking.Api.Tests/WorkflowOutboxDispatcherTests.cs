using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

[Collection(MessagingCollection.Name)]
public sealed class WorkflowOutboxDispatcherTests(MessagingTestFixture fixture)
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    [Fact]
    public async Task NotifyRabbitMq_AfterCommit_DispatchesWithoutWaitingForTheFallbackPoll()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await fixture.ResetWorkflowQueuesAsync(ct);
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<WorkflowOutboxDispatcher>();
        var wakeUp = provider.GetRequiredService<IOutboxWakeUp>();
        await dispatcher.StartAsync(ct);

        try
        {
            // The first publish pays for the connection, so it stays outside the measured part.
            await DispatchOneAsync(wakeUp, ct);

            long start = Clock.GetTimestamp();
            for (int i = 0; i < 6; i++)
            {
                await DispatchOneAsync(wakeUp, ct);
            }

            // One after another, six rows need at least 25 seconds when only the 5 second poll finds them.
            Assert.InRange(Clock.GetElapsedTime(start), TimeSpan.Zero, TimeSpan.FromSeconds(12));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_BrokerDownThenBack_DeliversEveryCommittedRow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await fixture.ResetWorkflowQueuesAsync(ct);
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<WorkflowOutboxDispatcher>();
        var wakeUp = provider.GetRequiredService<IOutboxWakeUp>();
        await dispatcher.StartAsync(ct);

        try
        {
            // Leaves a pooled channel behind, which the outage then breaks.
            await DispatchOneAsync(wakeUp, ct);

            Guid[] ids;
            await fixture.StopBrokerAsync(ct);
            try
            {
                ids = await SeedAsync(30, ct);
                wakeUp.NotifyRabbitMq();

                Assert.True(
                    await WaitUntilAsync(() => AnyAsync(ids, m => m.LastError != null, ct), ct),
                    "The outage was never recorded on a row."
                );
                Assert.False(await AnyAsync(ids, m => m.DispatchedAtUtc != null, ct));
            }
            finally
            {
                await fixture.StartBrokerAsync(CancellationToken.None);
            }

            Assert.True(await WaitForDispatchAsync(ids, ct), "Rows were not dispatched after the broker returned.");

            // At least once: a confirm lost in the outage may repeat a message, but none may be missing.
            var delivered = await fixture.DrainQueueAsync(WorkflowTopology.MatchingQueueName, ct);
            Assert.Empty(ids.Select(id => id.ToString()).Except(delivered.Select(m => m.MessageId)));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_TwoInstancesCompeting_PublishesEachRowOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await fixture.ResetWorkflowQueuesAsync(ct);
        Guid[] ids = await SeedAsync(200, ct);
        await using ServiceProvider first = fixture.CreateServiceProvider();
        await using ServiceProvider second = fixture.CreateServiceProvider();
        var firstDispatcher = first.GetRequiredService<WorkflowOutboxDispatcher>();
        var secondDispatcher = second.GetRequiredService<WorkflowOutboxDispatcher>();

        await Task.WhenAll(firstDispatcher.StartAsync(ct), secondDispatcher.StartAsync(ct));
        try
        {
            Assert.True(await WaitForDispatchAsync(ids, ct), "The backlog was not dispatched.");
        }
        finally
        {
            await Task.WhenAll(
                firstDispatcher.StopAsync(CancellationToken.None),
                secondDispatcher.StopAsync(CancellationToken.None)
            );
        }

        var delivered = await fixture.DrainQueueAsync(WorkflowTopology.MatchingQueueName, ct);
        string[] expected = [.. ids.Select(id => id.ToString()).Order(StringComparer.Ordinal)];
        string?[] actual =
        [
            .. delivered.Select(m => m.MessageId).Where(expected.Contains).Order(StringComparer.Ordinal),
        ];
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ExecuteAsync_UnroutableOrDelayedRow_StaysPendingWhileOthersGoOut()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await fixture.ResetWorkflowQueuesAsync(ct);
        DateTimeOffset now = Clock.GetUtcNow();
        OutboxMessage unroutable = new()
        {
            Id = Guid.CreateVersion7(),
            Transport = OutboxTransport.RabbitMq,
            Destination = "no.such.queue",
            MessageKey = "1",
            EventType = "no.such.queue",
            Payload = "{}",
            CreatedAtUtc = now.AddMinutes(-1),
        };
        OutboxMessage delayed = WorkflowMessages.OfferExpired(new OfferExpiry(1, now.AddHours(1)), now.AddMinutes(-1));
        OutboxMessage normal = NewSlotOpened(now);
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            db.OutboxMessages.AddRange(unroutable, delayed, normal);
            await db.SaveChangesAsync(ct);
        }

        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var dispatcher = provider.GetRequiredService<WorkflowOutboxDispatcher>();
        await dispatcher.StartAsync(ct);
        try
        {
            Assert.True(await WaitForDispatchAsync([normal.Id], ct), "A failing row blocked the one behind it.");

            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            OutboxMessage failed = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == unroutable.Id, ct);
            Assert.Null(failed.DispatchedAtUtc);
            Assert.NotNull(failed.LastError);
            Assert.True(failed.DispatchAttempts >= 1);
            Assert.False(await AnyAsync([delayed.Id], m => m.DispatchedAtUtc != null || m.DispatchAttempts > 0, ct));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);

            // The collection shares this table, and the unroutable row would keep failing in later tests.
            await using PatientBookingDbContext db = fixture.CreateRawDbContext();
            await db
                .OutboxMessages
                .Where(m => m.Id == unroutable.Id || m.Id == delayed.Id)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PublishAsync_OfferMade_ReachesMatchingQueueAsExpiryAfterTtl()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await fixture.ResetWorkflowQueuesAsync(ct);
        await using ServiceProvider provider = fixture.CreateServiceProvider();
        var publisher = provider.GetRequiredService<IWorkflowCommandPublisher>();
        DateTimeOffset now = Clock.GetUtcNow();
        OutboxMessage message = WorkflowMessages.OfferMade(new OfferExpiry(42, now + MessagingTestFixture.OfferTtl), now);

        long start = Clock.GetTimestamp();
        Assert.True(await publisher.PublishAsync(message, ct));

        List<(string? MessageId, string Body)> expired = [];
        Assert.True(
            await WaitUntilAsync(
                async () =>
                {
                    expired = await fixture.DrainQueueAsync(WorkflowTopology.MatchingQueueName, ct);
                    return expired.Count > 0;
                },
                ct
            ),
            "The expiry never reached the matching queue."
        );
        Assert.True(Clock.GetElapsedTime(start) >= MessagingTestFixture.OfferTtl);
        Assert.Equal((message.Id.ToString(), message.Payload), Assert.Single(expired));
    }

    private static OutboxMessage NewSlotOpened(DateTimeOffset now) =>
        WorkflowMessages.SlotOpened(new SlotOpened(1, now.AddDays(1), now.AddDays(1).AddMinutes(30)), now);

    private async Task<Guid[]> SeedAsync(int count, CancellationToken ct)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        OutboxMessage[] messages = [.. Enumerable.Range(0, count).Select(_ => NewSlotOpened(now))];
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        db.OutboxMessages.AddRange(messages);
        await db.SaveChangesAsync(ct);
        return [.. messages.Select(m => m.Id)];
    }

    private async Task DispatchOneAsync(IOutboxWakeUp wakeUp, CancellationToken ct)
    {
        Guid[] ids = await SeedAsync(1, ct);
        wakeUp.NotifyRabbitMq();
        Assert.True(await WaitForDispatchAsync(ids, ct), "The row was not dispatched.");
    }

    private Task<bool> WaitForDispatchAsync(Guid[] ids, CancellationToken ct) =>
        WaitUntilAsync(async () => !await AnyAsync(ids, m => m.DispatchedAtUtc == null, ct), ct);

    private async Task<bool> AnyAsync(
        Guid[] ids,
        System.Linq.Expressions.Expression<Func<OutboxMessage, bool>> predicate,
        CancellationToken ct
    )
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.OutboxMessages.Where(m => ids.Contains(m.Id)).AnyAsync(predicate, ct);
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
