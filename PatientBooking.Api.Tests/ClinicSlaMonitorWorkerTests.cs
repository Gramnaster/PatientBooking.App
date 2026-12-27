using System.Collections.Concurrent;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Default settings: fifteen minutes of consultations against a thirty minute average wait. Every test has its own topic and group.
[Collection(KafkaCollection.Name)]
public sealed class ClinicSlaMonitorWorkerTests(KafkaTestFixture fixture) : IAsyncLifetime
{
    private const int ClinicId = 8801;
    private const int MonitorFailed = 4006;
    private const long Breach = (30 * 60) + 1;
    private static readonly DateTimeOffset Noon = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly RecordingClinicNotifier notifier = new();
    private readonly RecordingLogger<ClinicSlaMonitorWorker> log = new();
    private readonly BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "sla");

    public async ValueTask InitializeAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await NewProvisioner().EnsureAsync(ct);
        await stream.WaitUntilReadyAsync(ct);
    }

    // The runner prints this only for a failed test.
    public ValueTask DisposeAsync()
    {
        foreach ((EventId id, string text) in log.Entries)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{id.Id}: {text}");
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ExecuteAsync_AverageOverTheLimit_AlertsOnceAndCommits()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await ProduceAsync(ct, Started(-10, 0), Started(-5, 2 * Breach), Started(-1, Breach));

        await RunUntilCaughtUpAsync(Noon, ct);

        Assert.Equal(
            new ClinicSlaAlertNotification(ClinicId, Breach, 1800, 2, Noon.AddMinutes(-20), Noon.AddMinutes(-5)),
            Assert.Single(notifier.Alerts)
        );
        Assert.Single(log.Entries, e => e.Id.Id == 4007);
    }

    // The throw lands between the alert and the offset commit, so a repeat must carry the same identity.
    [Fact]
    public async Task ExecuteAsync_StoppedBetweenAlertAndCommit_RepeatsTheSameAlertAndCommits()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ThrowOnFirstAlert();
        await ProduceAsync(ct, Started(-1, Breach));

        await RunUntilCaughtUpAsync(Noon, ct);

        Assert.Equal(2, notifier.Alerts.Count);
        Assert.Single(notifier.Alerts.Distinct());
        Assert.Single(log.Entries, e => e.Id.Id == MonitorFailed);
    }

    [Fact]
    public async Task ExecuteAsync_RestartDuringABreach_DoesNotRepeatTheAlertAndStillCountsEarlierSamples()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await ProduceAsync(ct, Started(-10, Breach));
        await RunUntilCaughtUpAsync(Noon.AddMinutes(-10), ct);
        Assert.Single(notifier.Alerts);

        await ProduceAsync(ct, Started(-1, Breach));
        await RunUntilCaughtUpAsync(Noon, ct);
        Assert.Single(notifier.Alerts);

        await ProduceAsync(ct, Started(6, Breach));
        await RunUntilCaughtUpAsync(Noon.AddMinutes(6), ct);

        Assert.Equal(2, notifier.Alerts.Count);
        ClinicSlaAlertNotification last = notifier.Alerts.Last();
        Assert.Equal(Noon.AddMinutes(6), last.WindowEndUtc);
        Assert.Equal(2, last.WaitSampleCount);
    }

    [Fact]
    public async Task ExecuteAsync_NewEventOlderThanOneWindow_CountsButRaisesNothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await ProduceAsync(ct, Started(-2, 0), Started(-16, 62 * 60));

        await RunUntilCaughtUpAsync(Noon, ct);

        Assert.Empty(notifier.Alerts);
    }

    [Fact]
    public async Task ExecuteAsync_BacklogWithAnOldAndALiveBreach_RaisesOnlyTheLiveOne()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await ProduceAsync(ct, Started(-20, Breach), Started(-10, Breach));

        await RunUntilCaughtUpAsync(Noon, ct);

        Assert.Equal(Noon.AddMinutes(-10), Assert.Single(notifier.Alerts).WindowEndUtc);
    }

    [Fact]
    public async Task ExecuteAsync_EventsThatCarryNoUsableWait_AreSkippedAndCommitted()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEvent undated = BookingEvents.Started(ClinicId, default, 100 * Breach);
        await stream.ProduceAsync(
            [
                (0, BookingEventStream.Message(Started(-1, null))),
                (0, BookingEventStream.Message(Started(16, 100 * Breach))),
                (0, BookingEventStream.Message(undated)),
                (0, BookingEventStream.Message(BookingEvents.CheckedIn(ClinicId, Noon))),
                (0, BookingEventStream.Message(ClinicId, payload: null)),
                (0, BookingEventStream.Message(ClinicId, Encoding.UTF8.GetBytes("""{"patientName":"Zorblat"}"""))),
            ],
            ct
        );

        await RunUntilCaughtUpAsync(Noon, ct);

        Assert.Empty(notifier.Alerts);
        Assert.DoesNotContain(log.Entries, e => e.Id.Id == MonitorFailed);
        Assert.DoesNotContain(log.Entries, e => e.Text.Contains("Zorblat", StringComparison.Ordinal));
    }

    // The group outlives a topic that was deleted and created again.
    [Fact]
    public async Task ExecuteAsync_CommittedOffsetPastTheEnd_TreatsEveryRecordAsNew()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await stream.SetCommittedAsync(100);
        await ProduceAsync(
            ct,
            Started(-5, 0),
            Started(-4, 0),
            Started(-3, 0),
            Started(-2, 0),
            Started(-1, 6 * Breach)
        );

        await RunUntilAsync(Noon, () => stream.ReadCommitted()[0].Offset.Value == 5, ct);

        Assert.Equal(5, Assert.Single(notifier.Alerts).WaitSampleCount);
    }

    [Fact]
    public async Task ExecuteAsync_SecondMemberJoinsWhileRecordsAreUncommitted_NeverLowersACommittedOffset()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using ClinicSlaMonitorWorker first = NewWorker(Noon);
        using ClinicSlaMonitorWorker second = NewWorker(Noon);
        ConcurrentQueue<long[]> seen = new();
        await first.StartAsync(ct);
        Task producing = ProduceSteadilyAsync(ct);
        await BookingEventStream.WaitAsync(() => Sample(seen).Sum() > 0, ct);
        await second.StartAsync(ct);
        while (!producing.IsCompleted)
        {
            Sample(seen);
        }

        await producing;
        await BookingEventStream.WaitAsync(stream.IsCaughtUp, ct);
        await first.StopAsync(ct);
        await second.StopAsync(ct);
        Sample(seen);

        AssertNeverLowered(seen);
        Assert.Empty(notifier.Alerts);
        Assert.DoesNotContain(log.Entries, e => e.Id.Id == MonitorFailed);
    }

    // The failure leaves uncommitted offsets behind exactly as a refused commit does.
    [Fact]
    public async Task ExecuteAsync_FailsBeforeCommitWithASecondMember_RejoinsAndContinues()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using ClinicSlaMonitorWorker first = NewWorker(Noon);
        using ClinicSlaMonitorWorker second = NewWorker(Noon);
        ConcurrentQueue<long[]> seen = new();
        await first.StartAsync(ct);
        await second.StartAsync(ct);
        await BookingEventStream.WaitAsync(async () => (await stream.ReadAssignmentsAsync()).Count == 2, ct);
        ThrowOnFirstAlert();

        await ProduceAsync(ct, Started(-3, 0), Started(-2, 3 * Breach));
        await BookingEventStream.WaitAsync(() => log.Entries.Any(e => e.Id.Id == MonitorFailed), ct);
        Sample(seen);
        await stream.ProduceAsync(
            stream.Partitions.Select(p => (p.Partition, BookingEventStream.Message(Started(-1, 0)))),
            ct
        );
        await BookingEventStream.WaitAsync(
            async () =>
            {
                Sample(seen);
                return stream.IsCaughtUp() && (await stream.ReadAssignmentsAsync()).Count == 2;
            },
            ct
        );
        await first.StopAsync(ct);
        await second.StopAsync(ct);

        AssertNeverLowered(seen);
        Assert.Single(notifier.Alerts.Distinct());
        Assert.Single(log.Entries, e => e.Id.Id == MonitorFailed);
    }

    private static BookingEvent Started(int minutesFromNoon, long? waitSeconds) =>
        BookingEvents.Started(ClinicId, Noon.AddMinutes(minutesFromNoon), waitSeconds);

    private static void AssertNeverLowered(IEnumerable<long[]> samples)
    {
        foreach ((long[] before, long[] after) in samples.Zip(samples.Skip(1)))
        {
            Assert.All(after.Zip(before), o => Assert.True(o.First >= o.Second, $"{o.First} is below {o.Second}."));
        }
    }

    // Partition 0 only, so the order of the events is the order they are read in.
    private async Task ProduceAsync(CancellationToken ct, params BookingEvent[] events)
    {
        foreach (BookingEvent started in events)
        {
            await stream.ProduceAsync([(0, BookingEventStream.Message(started))], ct);
        }
    }

    private async Task ProduceSteadilyAsync(CancellationToken ct)
    {
        for (int i = 0; i < 100; i++)
        {
            await stream.ProduceAsync(
                stream.Partitions.Select(p => (p.Partition, BookingEventStream.Message(Started(-1, 0)))),
                ct
            );
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
    }

    private long[] Sample(ConcurrentQueue<long[]> seen)
    {
        long[] committed = [.. stream.ReadCommitted().Select(o => Math.Max(0, o.Offset.Value))];
        seen.Enqueue(committed);
        return committed;
    }

    private void ThrowOnFirstAlert() =>
        notifier.OnAlert = _ =>
        {
            notifier.OnAlert = null;
            throw new InvalidOperationException("Stopped before the offset commit.");
        };

    private Task RunUntilCaughtUpAsync(DateTimeOffset now, CancellationToken ct) =>
        RunUntilAsync(now, stream.IsCaughtUp, ct);

    private async Task RunUntilAsync(DateTimeOffset now, Func<bool> condition, CancellationToken ct)
    {
        using ClinicSlaMonitorWorker worker = NewWorker(now);
        await worker.StartAsync(ct);
        await BookingEventStream.WaitAsync(condition, ct);
        await worker.StopAsync(ct);
    }

    private ClinicSlaMonitorWorker NewWorker(DateTimeOffset now) =>
        new(
            NewProvisioner(),
            notifier,
            Settings(),
            Options.Create(new ClinicSlaSettings()),
            new FixedUtcNow(now),
            log
        )
        {
            GroupId = stream.ConsumerGroup,
        };

    private BookingEventTopicProvisioner NewProvisioner() =>
        new(Settings(), TimeProvider.System) { Topic = stream.Topic };

    private IOptions<KafkaSettings> Settings() =>
        Options.Create(new KafkaSettings { BootstrapServers = fixture.BootstrapServers });

    // Timers still use the real clock.
    private sealed class FixedUtcNow(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
