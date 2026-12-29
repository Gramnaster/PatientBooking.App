using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The dispatcher's batching and pacing. The clock's timer fires only when a test says so.
[Collection(MessagingCollection.Name)]
public sealed class EmailOutboxDispatcherTests(MessagingTestFixture fixture)
{
    [Fact]
    public async Task ExecuteAsync_BacklogLargerThanOneBatch_DispatchesAllWithoutAnotherTick()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        CancellationToken ct = cts.Token;
        await SeedOutboxAsync(45, ct);
        StubPublisher publisher = new(confirms: true);
        await using ServiceProvider provider = fixture.CreateServiceProvider(publisherOverride: publisher);
        using EmailOutboxDispatcher dispatcher = CreateDispatcher(provider, new ManualTickClock());

        await dispatcher.StartAsync(ct);
        try
        {
            bool drained = await WaitUntilAsync(async () => await CountPendingAsync(ct) == 0, ct);

            Assert.True(drained, $"Rows still pending without a tick: {await CountPendingAsync(ct)}.");
            Assert.Equal(45, publisher.Attempts);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
            await ClearOutboxAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PublishNotConfirmed_AttemptsOneBatchPerTick()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        CancellationToken ct = cts.Token;
        await SeedOutboxAsync(25, ct);
        StubPublisher publisher = new(confirms: false);
        ManualTickClock clock = new();
        await using ServiceProvider provider = fixture.CreateServiceProvider(publisherOverride: publisher);
        using EmailOutboxDispatcher dispatcher = CreateDispatcher(provider, clock);

        await dispatcher.StartAsync(ct);
        try
        {
            Assert.True(await WaitUntilAsync(() => Task.FromResult(publisher.Attempts >= 20), ct));
            // A looping dispatcher would attempt many more batches in this window.
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            Assert.Equal(20, publisher.Attempts);

            clock.Tick();

            Assert.True(await WaitUntilAsync(() => Task.FromResult(publisher.Attempts >= 40), ct));
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            Assert.Equal(40, publisher.Attempts);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
            await ClearOutboxAsync(CancellationToken.None);
        }
    }

    private static EmailOutboxDispatcher CreateDispatcher(ServiceProvider provider, TimeProvider clock) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            clock,
            provider.GetRequiredService<ILogger<EmailOutboxDispatcher>>()
        );

    // Other tests in the collection can leave pending rows, so each test starts from an empty outbox.
    private async Task SeedOutboxAsync(int count, CancellationToken ct)
    {
        await ClearOutboxAsync(ct);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        for (int i = 0; i < count; i++)
        {
            EmailEnvelope evt = new(
                Guid.CreateVersion7(),
                $"backlog-{i}@patientbooking.test",
                "Test notification",
                "<p>Test body</p>",
                PlainTextBody: null,
                now,
                ExpiresAtUtc: null,
                Kind: "Test"
            );
            db.EmailOutboxMessages.Add(new EmailOutboxMessage
            {
                Id = evt.NotificationId,
                Recipient = evt.Recipient,
                Payload = JsonSerializer.Serialize(evt),
                CreatedAtUtc = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task ClearOutboxAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        await db.EmailOutboxMessages.ExecuteDeleteAsync(ct);
    }

    private async Task<int> CountPendingAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.EmailOutboxMessages.CountAsync(m => m.DispatchedAtUtc == null, ct);
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> predicate, CancellationToken ct)
    {
        DateTimeOffset deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(20);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            if (await predicate())
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }

        return await predicate();
    }

    private sealed class StubPublisher(bool confirms) : IEmailEventPublisher
    {
        private int attempts;

        public int Attempts => Volatile.Read(ref attempts);

        public Task<bool> PublishEmailAsync(EmailEnvelope evt, CancellationToken ct)
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(confirms);
        }
    }

    private sealed class ManualTickClock : TimeProvider
    {
        private Action? fire;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            fire = () => callback(state);
            return new InertTimer();
        }

        public void Tick() => fire!();

        private sealed class InertTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
