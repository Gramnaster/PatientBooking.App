using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Each test owns its clinic ids and consumer group. The metrics table has no foreign key to Clinics.
[Collection(KafkaCollection.Name)]
public sealed class ClinicMetricsProjectionStoreTests(KafkaTestFixture fixture)
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 21);

    private readonly ClinicMetricsProjectionStore store = new(fixture.DataSource, TimeProvider.System);

    [Fact]
    public async Task ApplyAsync_OneEventOfEachType_ChangesOnlyItsOwnColumns()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string group = "each-type";
        (BookingEvent Event, ClinicDailyMetrics Expected)[] cases =
        [
            (BookingEvents.Created(7001, Morning), Row(7001, created: 1)),
            (BookingEvents.CheckedIn(7002, Morning), Row(7002, checkedIn: 1)),
            (BookingEvents.Started(7003, Morning, 90), Row(7003, waitSeconds: 90, waitSamples: 1)),
            (BookingEvents.Started(7004, Morning, null), Row(7004)),
            (BookingEvents.Completed(7005, Morning, 95.50m), Row(7005, completed: 1, revenue: 95.50m)),
            (BookingEvents.Cancelled(7006, Morning), Row(7006, cancelled: 1)),
            (BookingEvents.NoShow(7007, Morning), Row(7007, noShow: 1)),
        ];

        IReadOnlyList<ClinicDailyMetrics> updated = await store.ApplyAsync(group, [.. cases.Select(c => c.Event)], ct);

        Assert.Equal(Describe(cases.Select(c => c.Expected)), Describe(updated));
        Assert.Equal(Describe(updated), Describe(await ReadAsync(7001, 7007, ct)));
    }

    [Fact]
    public async Task ApplyAsync_SameEventWithinAndAcrossBatches_CountsItOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string group = "duplicates";
        BookingEvent first = BookingEvents.Completed(7101, Morning, 100m);
        BookingEvent second = BookingEvents.Completed(7101, Morning, 50m);

        await store.ApplyAsync(group, [first, first], ct);
        await store.ApplyAsync(group, [first, second], ct);
        IReadOnlyList<ClinicDailyMetrics> repeated = await store.ApplyAsync(group, [second, first], ct);

        Assert.Empty(repeated);
        Assert.Equal(
            Describe([Row(7101, completed: 2, revenue: 150m)]),
            Describe(await ReadAsync(7101, 7101, ct))
        );
    }

    [Fact]
    public async Task ApplyAsync_EventsAroundUtcMidnight_LandOnTheirOwnDay()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset midnight = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

        await store.ApplyAsync(
            "midnight",
            [BookingEvents.Created(7201, midnight.AddMicroseconds(-1)), BookingEvents.Created(7201, midnight)],
            ct
        );

        IReadOnlyList<ClinicDailyMetrics> rows = await ReadAsync(7201, 7201, ct);
        Assert.Equal([Day, Day.AddDays(1)], rows.Select(r => r.DateUtc));
        Assert.All(rows, r => Assert.Equal(1, r.CreatedCount));
    }

    [Fact]
    public async Task ApplyAsync_ConcurrentCallsWithOverlappingEvents_CountEachOnceWithoutDeadlock()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string group = "concurrent";
        BookingEvent[] events = [.. Enumerable.Range(0, 200).Select(i => BookingEvents.Created(7301 + (i % 5), Morning))];

        // Opposite orders would deadlock if the statements did not sort their rows.
        for (int round = 0; round < 10; round++)
        {
            BookingEvent[] part = [.. events.Skip(round * 20).Take(40)];
            await Task.WhenAll(
                store.ApplyAsync(group, part, ct),
                store.ApplyAsync(group, [.. part.Reverse()], ct),
                store.ApplyAsync(group, [.. part.Skip(10)], ct)
            );
        }

        IReadOnlyList<ClinicDailyMetrics> rows = await ReadAsync(7301, 7305, ct);
        Assert.Equal(5, rows.Count);
        Assert.All(rows, r => Assert.Equal(40, r.CreatedCount));
    }

    [Fact]
    public async Task ApplyAsync_ReplayInAnotherOrderAfterClearing_GivesIdenticalRows()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string group = "replay";
        BookingEvent[] events =
        [
            .. Enumerable.Range(0, 60).SelectMany(i =>
            {
                int clinicId = 7401 + (i % 3);
                DateTimeOffset at = Morning.AddHours(i);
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
        await store.ApplyAsync(group, events, ct);
        string before = Describe(await ReadAsync(7401, 7403, ct));

        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db.ProcessedKafkaEvents.Where(p => p.ConsumerGroup == group).ExecuteDeleteAsync(ct);
            await db.ClinicDailyMetrics.Where(m => m.ClinicId >= 7401 && m.ClinicId <= 7403).ExecuteDeleteAsync(ct);
        }

        foreach (BookingEvent[] batch in events.Reverse().Chunk(7))
        {
            await store.ApplyAsync(group, batch, ct);
        }

        Assert.Equal(before, Describe(await ReadAsync(7401, 7403, ct)));
    }

    private async Task<IReadOnlyList<ClinicDailyMetrics>> ReadAsync(int firstClinic, int lastClinic, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .ClinicDailyMetrics
            .AsNoTracking()
            .Where(m => m.ClinicId >= firstClinic && m.ClinicId <= lastClinic)
            .OrderBy(m => m.ClinicId)
            .ThenBy(m => m.DateUtc)
            .ToListAsync(ct);
    }

    private static string Describe(IEnumerable<ClinicDailyMetrics> rows) =>
        string.Join(
            '\n',
            rows
                .OrderBy(r => r.ClinicId)
                .ThenBy(r => r.DateUtc)
                .Select(r => JsonSerializer.Serialize(new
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
                    Revenue = decimal.Round(r.ConfirmedRevenue, 2) + 0.00m,
                    r.UpdatedAtUtc,
                }))
        );

    private static ClinicDailyMetrics Row(
        int clinicId,
        int created = 0,
        int checkedIn = 0,
        int completed = 0,
        int cancelled = 0,
        int noShow = 0,
        long waitSeconds = 0,
        int waitSamples = 0,
        decimal revenue = 0m
    ) =>
        new()
        {
            ClinicId = clinicId,
            DateUtc = Day,
            CreatedCount = created,
            CheckedInCount = checkedIn,
            CompletedCount = completed,
            CancelledCount = cancelled,
            NoShowCount = noShow,
            TotalWaitSeconds = waitSeconds,
            WaitSampleCount = waitSamples,
            ConfirmedRevenue = revenue,
            UpdatedAtUtc = Morning,
        };
}
