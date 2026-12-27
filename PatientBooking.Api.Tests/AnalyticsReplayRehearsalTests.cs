using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// A seeded topic that still holds every event is replayed. One that lost records is refused, not repaired.
[Collection(KafkaCollection.Name)]
public sealed class AnalyticsReplayRehearsalTests(KafkaTestFixture fixture)
{
    // Past days only, so the notifier would stay silent even without a sink.
    private static readonly DateTimeOffset FirstDay = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact]
    public async Task ReplayAsync_FullyRetainedTopic_RebuildsAnEmptyDatabaseAndRepeatsWithoutChange()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "replay");
        string suffix = Guid.NewGuid().ToString("N");
        string originalName = $"replay_original_{suffix}";
        string rebuiltName = $"replay_rebuilt_{suffix}";
        ReplayTarget original = TargetFor(stream) with { Database = originalName };
        ReplayTarget rebuilt = original with { Database = rebuiltName };
        ReplayRehearsal rehearsal = new(new HashSet<ReplayTarget> { original, rebuilt });
        RecordingClinicNotifier sink = new();
        await using NpgsqlDataSource originalSource = fixture.CreateDataSource(originalName);
        await using NpgsqlDataSource rebuiltSource = fixture.CreateDataSource(rebuiltName);
        await using PatientBookingDbContext originalDb = BookingEndpointTestFixture.CreateRawDbContext(originalSource);
        await using PatientBookingDbContext rebuiltDb = BookingEndpointTestFixture.CreateRawDbContext(rebuiltSource);
        try
        {
            await originalDb.Database.MigrateAsync(ct);
            await rebuiltDb.Database.MigrateAsync(ct);
            await NewProvisioner(stream.Topic).EnsureAsync(ct);
            BookingEvent[] events = SeedEvents();

            // The first event arrives again on every partition.
            await stream.ProduceAsync(
                [
                    .. events.Select((e, i) => (new Partition(i % 3), BookingEventStream.Message(e))),
                    .. stream.Partitions.Select(p => (p.Partition, BookingEventStream.Message(events[0]))),
                ],
                ct
            );

            await rehearsal.ReplayAsync(original, originalSource, sink, ct);
            string first = await DescribeAsync(originalDb, ct);
            await rehearsal.ReplayAsync(rebuilt, rebuiltSource, sink, ct);
            string second = await DescribeAsync(rebuiltDb, ct);
            int claims = await rebuiltDb.ProcessedKafkaEvents.CountAsync(ct);
            await rehearsal.ReplayAsync(rebuilt, rebuiltSource, sink, ct);
            string repeated = await DescribeAsync(rebuiltDb, ct);
            int claimsAfterRepeat = await rebuiltDb.ProcessedKafkaEvents.CountAsync(ct);
            await WriteEvidenceAsync(
                "replay-evidence.json",
                new
                {
                    stream.Topic,
                    stream.ConsumerGroup,
                    DatabaseServer = $"{original.DatabaseHost}:{original.DatabasePort}",
                    Databases = new[] { original.Database, rebuilt.Database },
                    UniqueEvents = events.Length,
                    Offsets = stream
                        .ReadWatermarks()
                        .Zip(stream.ReadCommitted(), (p, c) => new
                        {
                            Partition = p.Partition.Partition.Value,
                            Earliest = p.Offsets.Low.Value,
                            End = p.Offsets.High.Value,
                            Committed = c.Offset.Value,
                        }),
                    Claims = claims,
                    ClaimsAfterRepeat = claimsAfterRepeat,
                    Original = first.Split('\n'),
                    Rebuilt = second.Split('\n'),
                    RebuiltEqualsOriginal = first == second,
                    RepeatChangedNothing = second == repeated,
                    HubTicks = sink.Ticks.Count,
                },
                ct
            );

            Assert.Equal(Describe(ExpectedRows()), first);
            Assert.Equal(first, second);
            Assert.Equal(second, repeated);
            Assert.Equal(events.Length, claims);
            Assert.Equal(claims, claimsAfterRepeat);
            Assert.Equal(events.Length + 3, stream.ReadWatermarks().Sum(p => p.Offsets.High.Value));
            Assert.All(stream.ReadWatermarks(), p => Assert.Equal(0, p.Offsets.Low.Value));
            Assert.Empty(sink.Ticks);
        }
        finally
        {
            await stream.DeleteGroupAsync();
            await stream.DeleteTopicAsync();
            await originalDb.Database.EnsureDeletedAsync(CancellationToken.None);
            await rebuiltDb.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("first-records-deleted")]
    [InlineData("fewer-records-than-claims")]
    public async Task ReplayAsync_TopicLostRecords_IsRefusedTwiceWithoutChangingAnything(string reason)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = BookingEventStream.CreateIsolated(fixture.BootstrapServers, "lost");
        BookingEventStream shorter = new(fixture.BootstrapServers, $"{stream.Topic}-shorter", stream.ConsumerGroup);
        string databaseName = $"replay_lost_{Guid.NewGuid():N}";
        ReplayTarget complete = TargetFor(stream) with { Database = databaseName };
        ReplayTarget recreated = complete with { Topic = shorter.Topic };
        ReplayRehearsal rehearsal = new(new HashSet<ReplayTarget> { complete, recreated });
        RecordingClinicNotifier sink = new();
        await using NpgsqlDataSource source = fixture.CreateDataSource(databaseName);
        await using PatientBookingDbContext db = BookingEndpointTestFixture.CreateRawDbContext(source);
        try
        {
            await db.Database.MigrateAsync(ct);
            await NewProvisioner(stream.Topic).EnsureAsync(ct);
            await NewProvisioner(shorter.Topic).EnsureAsync(ct);
            await stream.WaitUntilReadyAsync(ct);
            await shorter.WaitUntilReadyAsync(ct);
            await stream.ProduceAsync(SeedEvents(), ct);
            await rehearsal.ReplayAsync(complete, source, sink, ct);
            BookingEventStream lossy = reason == "first-records-deleted" ? stream : shorter;
            ReplayTarget target = lossy == stream ? complete : recreated;
            if (lossy == stream)
            {
                await stream.DeleteRecordsAsync();
            }
            else
            {
                await shorter.ProduceAsync([BookingEvents.Created(9001, FirstDay)], ct);
            }

            string before = await DescribeStateAsync(lossy, db, ct);
            InvalidOperationException first = await Assert.ThrowsAsync<InvalidOperationException>(
                () => rehearsal.ReplayAsync(target, source, sink, ct)
            );
            InvalidOperationException second = await Assert.ThrowsAsync<InvalidOperationException>(
                () => rehearsal.ReplayAsync(target, source, sink, ct)
            );
            string after = await DescribeStateAsync(lossy, db, ct);
            await WriteEvidenceAsync(
                $"replay-refused-{reason}.json",
                new { lossy.Topic, lossy.ConsumerGroup, first.Message, Before = before, After = after },
                ct
            );

            Assert.Contains("would lose history", first.Message, StringComparison.Ordinal);
            Assert.Equal(first.Message, second.Message);
            Assert.Equal(before, after);
            Assert.Equal(Describe(ExpectedRows()), await DescribeAsync(db, ct));
        }
        finally
        {
            await stream.DeleteGroupAsync();
            await stream.DeleteTopicAsync();
            await shorter.DeleteTopicAsync();
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    // The fixture's own database, production topic and production group stand in for a real environment.
    [Theory]
    [InlineData("not-listed")]
    [InlineData("other-database")]
    [InlineData("other-port")]
    public async Task ReplayAsync_TargetOutsideTheAllowlist_IsRefusedBeforeAnyWrite(string reason)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BookingEventStream stream = new(
            fixture.BootstrapServers,
            BookingEventTypes.Topic,
            ClinicAnalyticsProjectorWorker.ConsumerGroup
        );
        await NewProvisioner(stream.Topic).EnsureAsync(ct);
        await stream.ProduceAsync([BookingEvents.Created(9101, FirstDay)], ct);
        ReplayTarget real = TargetFor(stream);
        ReplayTarget unsafeTarget = reason switch
        {
            "other-database" => real with { Database = "somewhere_else" },
            "other-port" => real with { DatabasePort = real.DatabasePort + 1 },
            _ => real,
        };
        ReplayRehearsal rehearsal = new(
            reason == "not-listed" ? new HashSet<ReplayTarget>() : new HashSet<ReplayTarget> { unsafeTarget }
        );
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        string before = await DescribeStateAsync(stream, db, ct);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => rehearsal.ReplayAsync(unsafeTarget, fixture.DataSource, new RecordingClinicNotifier(), ct)
        );

        string after = await DescribeStateAsync(stream, db, ct);
        await WriteEvidenceAsync(
            $"replay-refused-{reason}.json",
            new { stream.Topic, stream.ConsumerGroup, refused.Message, Before = before, After = after },
            ct
        );
        Assert.Equal(before, after);
    }

    // The fixture's own database. Callers replace the name for a throwaway database on the same server.
    private ReplayTarget TargetFor(BookingEventStream stream)
    {
        NpgsqlConnectionStringBuilder server = new(fixture.DataSource.ConnectionString);
        return new ReplayTarget(
            fixture.BootstrapServers,
            stream.Topic,
            stream.ConsumerGroup,
            server.Host,
            server.Port,
            server.Database
        );
    }

    private BookingEventTopicProvisioner NewProvisioner(string topic) =>
        new(
            Options.Create(new KafkaSettings { BootstrapServers = fixture.BootstrapServers }),
            TimeProvider.System
        )
        {
            Topic = topic,
        };

    // One event of each type for three clinics on two days.
    private static BookingEvent[] SeedEvents() =>
        [
            .. Enumerable.Range(0, 6).SelectMany(i =>
            {
                int clinicId = 9001 + (i % 3);
                DateTimeOffset at = FirstDay.AddDays(i / 3);
                return (BookingEvent[])
                [
                    BookingEvents.Created(clinicId, at),
                    BookingEvents.CheckedIn(clinicId, at.AddMinutes(1)),
                    BookingEvents.Started(clinicId, at.AddMinutes(2), 60 + i),
                    BookingEvents.Completed(clinicId, at.AddMinutes(3), 10.25m + i),
                    BookingEvents.Cancelled(clinicId, at.AddMinutes(4)),
                    BookingEvents.NoShow(clinicId, at.AddMinutes(5)),
                ];
            }),
        ];

    private static IEnumerable<ClinicDailyMetrics> ExpectedRows() =>
        Enumerable.Range(0, 6).Select(i => new ClinicDailyMetrics
        {
            ClinicId = 9001 + (i % 3),
            DateUtc = DateOnly.FromDateTime(FirstDay.UtcDateTime).AddDays(i / 3),
            CreatedCount = 1,
            CheckedInCount = 1,
            CompletedCount = 1,
            CancelledCount = 1,
            NoShowCount = 1,
            TotalWaitSeconds = 60 + i,
            WaitSampleCount = 1,
            ConfirmedRevenue = 10.25m + i,
            UpdatedAtUtc = FirstDay.AddDays(i / 3).AddMinutes(5),
        });

    private static async Task<string> DescribeAsync(PatientBookingDbContext db, CancellationToken ct) =>
        Describe(await db.ClinicDailyMetrics.AsNoTracking().ToListAsync(ct));

    private static string Describe(IEnumerable<ClinicDailyMetrics> rows) =>
        string.Join(
            '\n',
            rows.OrderBy(r => r.ClinicId).ThenBy(r => r.DateUtc).Select(r => JsonSerializer.Serialize(new
            {
                r.ClinicId,
                r.DateUtc,
                r.CreatedCount,
                r.CheckedInCount,
                r.CompletedCount,
                r.CancelledCount,
                r.NoShowCount,
                r.TotalWaitSeconds,
                r.WaitSampleCount,
                Revenue = decimal.Round(r.ConfirmedRevenue, 2),
                r.UpdatedAtUtc,
            }))
        );

    private static async Task<string> DescribeStateAsync(
        BookingEventStream stream,
        PatientBookingDbContext db,
        CancellationToken ct
    )
    {
        string offsets = string.Join(
            ' ',
            stream.ReadWatermarks().Zip(stream.ReadCommitted(), (p, c) => $"{p.Offsets}/{c.Offset.Value}")
        );
        int claims = await db.ProcessedKafkaEvents.CountAsync(ct);
        return $"offsets {offsets}, claims {claims}, metrics {await DescribeAsync(db, ct)}";
    }

    // Test output folder, so the run leaves a record without touching the repository.
    private static Task WriteEvidenceAsync(string fileName, object evidence, CancellationToken ct) =>
        File.WriteAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, fileName),
            JsonSerializer.Serialize(evidence, Indented),
            ct
        );
}
