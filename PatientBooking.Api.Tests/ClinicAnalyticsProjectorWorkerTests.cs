using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Tests on the shared topic and group see each other's events, so each test asserts on its own clinic ids.
[Collection(KafkaCollection.Name)]
public sealed class ClinicAnalyticsProjectorWorkerTests(KafkaTestFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 21);

    private readonly RecordingClinicNotifier notifier = new();
    private readonly RecordingLogger<ClinicAnalyticsProjectorWorker> log = new();
    private readonly BookingEventStream shared = new(
        fixture.BootstrapServers,
        BookingEventTypes.Topic,
        ClinicAnalyticsProjectorWorker.ConsumerGroup
    );

    public async ValueTask InitializeAsync() =>
        await NewProvisioner(shared).EnsureAsync(TestContext.Current.CancellationToken);

    // The runner prints this only for a failed test, a timed-out wait included.
    public ValueTask DisposeAsync()
    {
        foreach ((EventId id, string text) in log.Entries)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{id.Id}: {text}");
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ExecuteAsync_EventsOfTodayAndYesterday_StoresBothAndTicksTodayOnly()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await shared.ProduceAsync(
            [
                BookingEvents.Started(8001, Now, 100),
                BookingEvents.Started(8001, Now.AddMinutes(1), 200),
                BookingEvents.Completed(8001, Now.AddMinutes(2), 95m),
                BookingEvents.Created(8002, Now.AddDays(-1)),
            ],
            ct
        );

        await RunUntilCaughtUpAsync(ct);

        ClinicDailyMetrics today = Assert.Single(await ReadAsync(8001, ct));
        Assert.Equal(Today, today.DateUtc);
        Assert.Equal(300, today.TotalWaitSeconds);
        Assert.Equal(2, today.WaitSampleCount);
        Assert.Equal(95m, today.ConfirmedRevenue);
        Assert.Equal(Today.AddDays(-1), Assert.Single(await ReadAsync(8002, ct)).DateUtc);
        var last = notifier.Ticks.Last(t => t.ClinicId == 8001);
        Assert.Equal(1, last.CompletedCount);
        Assert.Equal(300, last.TotalWaitSeconds);
        Assert.All(notifier.Ticks, t => Assert.Equal(Today, t.DateUtc));
    }

    // The throw lands between the database commit and the offset commit, so it also covers crash redelivery.
    [Fact]
    public async Task ExecuteAsync_TickThrowsThenRestart_CountsOnceAdvancesTheOffsetAndTicksLaterEvents()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "tick");
        int thrown = 0;
        notifier.OnTick = _ =>
        {
            notifier.OnTick = null;
            thrown++;
            throw new InvalidOperationException("Stopped before the offset commit.");
        };
        using ClinicAnalyticsProjectorWorker worker = NewWorker(stream, notifier);
        await NewProvisioner(stream).EnsureAsync(ct);
        await stream.WaitUntilReadyAsync(ct);
        await stream.ProduceAsync([(0, BookingEventStream.Message(BookingEvents.Created(8101, Now)))], ct);

        await worker.StartAsync(ct);
        await BookingEventStream.WaitAsync(() => log.Entries.Any(e => e.Id.Id == 4003), ct);
        await BookingEventStream.WaitAsync(() => stream.ReadCommitted()[0].Offset.Value == 1, ct);

        Assert.Equal(1, thrown);
        Assert.Single(log.Entries, e => e.Id.Id == 4003);
        Assert.Equal(1, Assert.Single(await ReadAsync(8101, ct)).CreatedCount);
        Assert.Equal(1, await CountClaimsAsync(stream.ConsumerGroup, ct));
        Assert.Single(notifier.Ticks);

        await stream.ProduceAsync([(0, BookingEventStream.Message(BookingEvents.Created(8101, Now)))], ct);
        await BookingEventStream.WaitAsync(() => stream.ReadCommitted()[0].Offset.Value == 2, ct);
        await worker.StopAsync(ct);

        Assert.Equal(2, Assert.Single(await ReadAsync(8101, ct)).CreatedCount);
        Assert.Equal([1, 2], notifier.Ticks.Select(t => t.CreatedCount));

        using ClinicAnalyticsProjectorWorker restarted = NewWorker(stream, notifier);
        await restarted.StartAsync(ct);
        await stream.ProduceAsync([(0, BookingEventStream.Message(BookingEvents.Created(8101, Now)))], ct);
        await BookingEventStream.WaitAsync(() => stream.ReadCommitted()[0].Offset.Value == 3, ct);
        await restarted.StopAsync(ct);

        Assert.Equal(3, Assert.Single(await ReadAsync(8101, ct)).CreatedCount);
        Assert.Equal(3, await CountClaimsAsync(stream.ConsumerGroup, ct));
        Assert.Equal([1, 2, 3], notifier.Ticks.Select(t => t.CreatedCount));
        Assert.Single(log.Entries, e => e.Id.Id == 4003);
    }

    [Fact]
    public async Task ExecuteAsync_DatabaseFails_CommitsNoOffsetAndRecovers()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await RunUntilCaughtUpAsync(ct);
        await shared.ProduceAsync([BookingEvents.Created(8201, Now)], ct);
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        using ClinicAnalyticsProjectorWorker worker = NewWorker(shared, notifier);
        await db.Database.ExecuteSqlAsync($"""ALTER TABLE "ClinicDailyMetrics" RENAME TO "MetricsAway" """, ct);
        try
        {
            await worker.StartAsync(ct);
            await BookingEventStream.WaitAsync(() => log.Entries.Any(e => e.Id.Id == 4003), ct);
            Assert.False(shared.IsCaughtUp());
        }
        finally
        {
            await db.Database.ExecuteSqlAsync(
                $"""ALTER TABLE "MetricsAway" RENAME TO "ClinicDailyMetrics" """,
                CancellationToken.None
            );
        }

        await BookingEventStream.WaitAsync(shared.IsCaughtUp, ct);
        await worker.StopAsync(ct);

        Assert.Equal(1, Assert.Single(await ReadAsync(8201, ct)).CreatedCount);
    }

    [Fact]
    public async Task ExecuteAsync_OnlyInvalidMessages_SkipsThemWithoutClaimsOrPayloadInLogs()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await RunUntilCaughtUpAsync(ct);
        int claimsBefore = await CountClaimsAsync(shared.ConsumerGroup, ct);
        int skippedBefore = CountSkipped();
        byte[]?[] payloads =
        [
            null,
            [0x7B, 0xFF, 0xFE],
            Encoding.UTF8.GetBytes("""{"patientName":"Zorblat"}"""),
            BookingEventStream.Serialize(BookingEvents.Created(8301, Now) with { SchemaVersion = 2 }),
        ];

        await shared.ProduceAsync(payloads.Select(p => (Partition.Any, BookingEventStream.Message(8301, p))), ct);
        await RunUntilCaughtUpAsync(ct);

        Assert.Equal(skippedBefore + payloads.Length, CountSkipped());
        Assert.Equal(claimsBefore, await CountClaimsAsync(shared.ConsumerGroup, ct));
        Assert.Empty(await ReadAsync(8301, ct));
        Assert.DoesNotContain(log.Entries, e => e.Text.Contains("Zorblat", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Entries, e => e.Id.Id == 4003);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_UnreadRecordsDeletedFromTheTopic_LogsTheLoss(bool withoutCommittedOffset)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await RunUntilCaughtUpAsync(ct);
        Assert.DoesNotContain(log.Entries, e => e.Id.Id == 4005);
        await shared.ProduceAsync([BookingEvents.Created(8401, Now)], ct);
        await shared.DeleteRecordsAsync();
        if (withoutCommittedOffset)
        {
            await shared.DeleteGroupAsync();
        }

        using ClinicAnalyticsProjectorWorker worker = NewWorker(shared, notifier);
        await worker.StartAsync(ct);
        await BookingEventStream.WaitAsync(() => log.Entries.Any(e => e.Id.Id == 4005), ct);
        await worker.StopAsync(ct);

        // Restores committed offsets for the tests after this one.
        await shared.ProduceAsync(
            shared.Partitions.Select(p => (p.Partition, BookingEventStream.Message(8401, payload: null))),
            ct
        );
        await RunUntilCaughtUpAsync(ct);
    }

    [Fact]
    public async Task ExecuteAsync_TwoWorkersInTheGroup_ShareThePartitionsAndCountEveryEventOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "pair");
        RecordingClinicNotifier[] notifiers = [new(), new()];
        using ClinicAnalyticsProjectorWorker first = NewWorker(stream, notifiers[0]);
        using ClinicAnalyticsProjectorWorker second = NewWorker(stream, notifiers[1]);
        await NewProvisioner(stream).EnsureAsync(ct);
        await stream.WaitUntilReadyAsync(ct);
        await first.StartAsync(ct);
        await second.StartAsync(ct);
        IReadOnlyList<IReadOnlyList<int>> assigned = await WaitForBothMembersAsync(stream, ct);

        // Clinic 8501 + p goes to partition p, so a tick shows which worker read that partition.
        await stream.ProduceAsync(
            Enumerable
                .Range(0, 300)
                .Select(i => (
                    new Partition(i % 3),
                    BookingEventStream.Message(BookingEvents.Created(8501 + (i % 3), Now))
                )),
            ct
        );
        await BookingEventStream.WaitAsync(stream.IsCaughtUp, ct);
        await first.StopAsync(ct);
        await second.StopAsync(ct);

        IReadOnlyList<ClinicDailyMetrics>[] rows =
        [
            await ReadAsync(8501, ct),
            await ReadAsync(8502, ct),
            await ReadAsync(8503, ct),
        ];
        var claims = await CountClaimsAsync(stream.ConsumerGroup, ct);
        string failures = string.Join('\n', log.Entries.Where(e => e.Id.Id == 4003).Select(e => e.Text));

        // Together, so a restarted worker cannot hide a lost or repeated event.
        Assert.Multiple(
            () => Assert.Equal(100, Assert.Single(rows[0]).CreatedCount),
            () => Assert.Equal(100, Assert.Single(rows[1]).CreatedCount),
            () => Assert.Equal(100, Assert.Single(rows[2]).CreatedCount),
            () => Assert.Equal(300, claims),
            () => Assert.True(failures.Length == 0, failures),
            () =>
                Assert.Equal(
                    DescribeAssignments(assigned),
                    DescribeAssignments(notifiers.Select(n => n.Ticks.Select(t => t.ClinicId - 8501).Distinct()))
                ),
            () => Assert.DoesNotContain(log.Entries, e => e.Id.Id == 4003)
        );
    }

    [Fact]
    public async Task ExecuteAsync_TwoWorkersHoldTheSameEventAtOnce_StoreOneClaimAndOneEffect()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "same");
        BookingEvent duplicate = BookingEvents.Completed(8551, Now, 95m);
        using ClinicAnalyticsProjectorWorker first = NewWorker(stream, notifier);
        using ClinicAnalyticsProjectorWorker second = NewWorker(stream, notifier);
        await NewProvisioner(stream).EnsureAsync(ct);
        await stream.WaitUntilReadyAsync(ct);
        await first.StartAsync(ct);
        await second.StartAsync(ct);
        await WaitForBothMembersAsync(stream, ct);

        // An open claim on the same id holds both workers inside their own transactions until it rolls back.
        await using (PatientBookingDbContext blocker = fixture.CreateRawDbContext())
        {
            await using var claim = await blocker.Database.BeginTransactionAsync(ct);
            await blocker.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "ProcessedKafkaEvents" ("ConsumerGroup", "EventId", "ProcessedAtUtc")
                VALUES ({stream.ConsumerGroup}, {duplicate.EventId}, now())
                """,
                ct
            );
            await stream.ProduceAsync(
                stream.Partitions.Select(p => (p.Partition, BookingEventStream.Message(duplicate))),
                ct
            );
            await BookingEventStream.WaitAsync(async () => await CountBlockedClaimsAsync(ct) == 2, ct);
            await claim.RollbackAsync(ct);
        }

        await BookingEventStream.WaitAsync(stream.IsCaughtUp, ct);
        await first.StopAsync(ct);
        await second.StopAsync(ct);

        ClinicDailyMetrics row = Assert.Single(await ReadAsync(8551, ct));
        Assert.Equal(1, row.CompletedCount);
        Assert.Equal(95m, row.ConfirmedRevenue);
        Assert.Equal(1, await CountClaimsAsync(stream.ConsumerGroup, ct));
        Assert.Single(notifier.Ticks);
    }

    [Fact]
    public async Task ExecuteAsync_ReplayFromOffsetZeroAfterClearing_RebuildsIdenticalRows()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string group = ClinicAnalyticsProjectorWorker.ConsumerGroup;
        await shared.ProduceAsync(
            [
                .. Enumerable.Range(0, 40).SelectMany(i => (BookingEvent[])
                [
                    BookingEvents.Created(8601, Now.AddHours(-i)),
                    BookingEvents.Started(8601, Now.AddHours(-i), i),
                    BookingEvents.Completed(8601, Now.AddHours(-i), 10.10m * i),
                ]),
            ],
            ct
        );
        await RunUntilCaughtUpAsync(ct);
        string before = Describe(await ReadAsync(8601, ct));

        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db.ProcessedKafkaEvents.Where(p => p.ConsumerGroup == group).ExecuteDeleteAsync(ct);
            await db.ClinicDailyMetrics.ExecuteDeleteAsync(ct);
        }

        await shared.DeleteGroupAsync();
        await RunUntilCaughtUpAsync(ct);

        Assert.NotEqual(string.Empty, before);
        Assert.Equal(before, Describe(await ReadAsync(8601, ct)));
    }

    private ClinicAnalyticsProjectorWorker NewWorker(BookingEventStream stream, RecordingClinicNotifier target) =>
        new(
            new ClinicMetricsProjectionStore(fixture.DataSource, TimeProvider.System),
            NewProvisioner(stream),
            target,
            Settings(),
            new FixedUtcNow(),
            log
        )
        {
            GroupId = stream.ConsumerGroup,
        };

    private BookingEventTopicProvisioner NewProvisioner(BookingEventStream stream) =>
        new(Settings(), TimeProvider.System) { Topic = stream.Topic };

    private IOptions<KafkaSettings> Settings() =>
        Options.Create(new KafkaSettings { BootstrapServers = fixture.BootstrapServers });

    private async Task RunUntilCaughtUpAsync(CancellationToken ct)
    {
        using ClinicAnalyticsProjectorWorker worker = NewWorker(shared, notifier);
        await worker.StartAsync(ct);
        await BookingEventStream.WaitAsync(shared.IsCaughtUp, ct);
        await worker.StopAsync(ct);
    }

    // The first assignment can give one worker everything, so this waits for a split that covers all partitions.
    private static async Task<IReadOnlyList<IReadOnlyList<int>>> WaitForBothMembersAsync(
        BookingEventStream stream,
        CancellationToken ct
    )
    {
        IReadOnlyList<IReadOnlyList<int>> assigned = [];
        await BookingEventStream.WaitAsync(
            async () =>
            {
                assigned = await stream.ReadAssignmentsAsync();
                return assigned.Count == 2 && assigned.All(m => m.Count > 0) &&
                    assigned.SelectMany(m => m).Order().SequenceEqual([0, 1, 2]);
            },
            ct
        );
        return assigned;
    }

    private static string DescribeAssignments(IEnumerable<IEnumerable<int>> members) =>
        string.Join(" | ", members.Select(m => string.Join(',', m.Order())).Order(StringComparer.Ordinal));

    private int CountSkipped() => log.Entries.Count(e => e.Id.Id == 4004);

    private async Task<int> CountClaimsAsync(string consumerGroup, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.ProcessedKafkaEvents.CountAsync(p => p.ConsumerGroup == consumerGroup, ct);
    }

    private async Task<int> CountBlockedClaimsAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .Database
            .SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                    AND query LIKE 'INSERT INTO "ProcessedKafkaEvents"%'
                """
            )
            .SingleAsync(ct);
    }

    private async Task<IReadOnlyList<ClinicDailyMetrics>> ReadAsync(int clinicId, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .ClinicDailyMetrics
            .AsNoTracking()
            .Where(m => m.ClinicId == clinicId)
            .OrderBy(m => m.DateUtc)
            .ToListAsync(ct);
    }

    private static string Describe(IEnumerable<ClinicDailyMetrics> rows) =>
        string.Join('\n', rows.Select(r => JsonSerializer.Serialize(r)));

    // A fixed day, so a run across midnight UTC keeps one "today". Timers still use the real clock.
    private sealed class FixedUtcNow : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
