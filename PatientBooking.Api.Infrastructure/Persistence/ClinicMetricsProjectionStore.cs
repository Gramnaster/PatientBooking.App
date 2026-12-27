using Npgsql;
using NpgsqlTypes;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence;

// Applies booking events to ClinicDailyMetrics once per event id, in any order and however often they arrive.
public sealed class ClinicMetricsProjectionStore(NpgsqlDataSource dataSource, TimeProvider clock)
{
    private const int CommandTimeoutSeconds = 30;

    // Both statements lock rows in sorted order, so two instances cannot deadlock during a rebalance.
    private const string ClaimSql =
        """
        INSERT INTO "ProcessedKafkaEvents" ("ConsumerGroup", "EventId", "ProcessedAtUtc")
        SELECT @group, id, @now FROM unnest(@ids) AS t(id) ORDER BY id
        ON CONFLICT DO NOTHING
        RETURNING "EventId"
        """;

    private const string UpsertSql =
        """
        INSERT INTO "ClinicDailyMetrics" AS m (
            "ClinicId", "DateUtc", "CreatedCount", "CheckedInCount", "CompletedCount", "CancelledCount",
            "NoShowCount", "TotalWaitSeconds", "WaitSampleCount", "ConfirmedRevenue", "UpdatedAtUtc")
        SELECT * FROM unnest(
            @clinicIds, @dates, @created, @checkedIn, @completed, @cancelled,
            @noShow, @waitSeconds, @waitSamples, @revenue, @updatedAt
        ) AS t(clinic_id, date_utc, created, checked_in, completed, cancelled,
               no_show, wait_seconds, wait_samples, revenue, updated_at)
        ORDER BY clinic_id, date_utc
        ON CONFLICT ("ClinicId", "DateUtc") DO UPDATE SET
            "CreatedCount" = m."CreatedCount" + excluded."CreatedCount",
            "CheckedInCount" = m."CheckedInCount" + excluded."CheckedInCount",
            "CompletedCount" = m."CompletedCount" + excluded."CompletedCount",
            "CancelledCount" = m."CancelledCount" + excluded."CancelledCount",
            "NoShowCount" = m."NoShowCount" + excluded."NoShowCount",
            "TotalWaitSeconds" = m."TotalWaitSeconds" + excluded."TotalWaitSeconds",
            "WaitSampleCount" = m."WaitSampleCount" + excluded."WaitSampleCount",
            "ConfirmedRevenue" = m."ConfirmedRevenue" + excluded."ConfirmedRevenue",
            "UpdatedAtUtc" = GREATEST(m."UpdatedAtUtc", excluded."UpdatedAtUtc")
        RETURNING "ClinicId", "DateUtc", "CreatedCount", "CheckedInCount", "CompletedCount", "CancelledCount",
            "NoShowCount", "TotalWaitSeconds", "WaitSampleCount", "ConfirmedRevenue", "UpdatedAtUtc"
        """;

    // Returns the new totals of every row it changed. Commits before returning.
    public async Task<IReadOnlyList<ClinicDailyMetrics>> ApplyAsync(
        string consumerGroup,
        IReadOnlyCollection<BookingEvent> events,
        CancellationToken ct
    )
    {
        Dictionary<Guid, BookingEvent> byId = new(events.Count);
        foreach (BookingEvent bookingEvent in events)
        {
            byId[bookingEvent.EventId] = bookingEvent;
        }

        if (byId.Count == 0)
        {
            return [];
        }

        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);

        List<Guid> claimed = await ClaimAsync(connection, transaction, consumerGroup, [.. byId.Keys], ct);
        List<ClinicDailyMetrics> updated = claimed.Count == 0
            ? []
            : await UpsertAsync(connection, transaction, Aggregate(claimed.Select(id => byId[id])), ct);

        await transaction.CommitAsync(ct);
        return updated;
    }

    private async Task<List<Guid>> ClaimAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string consumerGroup,
        Guid[] eventIds,
        CancellationToken ct
    )
    {
        await using NpgsqlCommand command = new(ClaimSql, connection, transaction)
        {
            CommandTimeout = CommandTimeoutSeconds,
        };
        command.Parameters.Add(new NpgsqlParameter<string>("group", consumerGroup));
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", NpgsqlDbType.TimestampTz)
        {
            TypedValue = clock.GetUtcNow(),
        });
        command.Parameters.Add(new NpgsqlParameter<Guid[]>("ids", eventIds) { DataTypeName = "uuid[]" });

        List<Guid> claimed = new(eventIds.Length);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            claimed.Add(reader.GetGuid(0));
        }

        return claimed;
    }

    private static List<Totals> Aggregate(IEnumerable<BookingEvent> events)
    {
        Dictionary<(int ClinicId, DateOnly DateUtc), Totals> rows = [];
        foreach (BookingEvent bookingEvent in events)
        {
            var date = DateOnly.FromDateTime(bookingEvent.OccurredAtUtc.UtcDateTime);
            if (!rows.TryGetValue((bookingEvent.ClinicId, date), out Totals? row))
            {
                row = new Totals(bookingEvent.ClinicId, date);
                rows.Add((bookingEvent.ClinicId, date), row);
            }

            row.Add(bookingEvent);
        }

        return [.. rows.Values];
    }

    private static async Task<List<ClinicDailyMetrics>> UpsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        List<Totals> rows,
        CancellationToken ct
    )
    {
        await using NpgsqlCommand command = new(UpsertSql, connection, transaction)
        {
            CommandTimeout = CommandTimeoutSeconds,
        };
        AddArray(command, "clinicIds", "integer[]", rows, r => r.ClinicId);
        AddArray(command, "dates", "date[]", rows, r => r.DateUtc);
        AddArray(command, "created", "integer[]", rows, r => r.Created);
        AddArray(command, "checkedIn", "integer[]", rows, r => r.CheckedIn);
        AddArray(command, "completed", "integer[]", rows, r => r.Completed);
        AddArray(command, "cancelled", "integer[]", rows, r => r.Cancelled);
        AddArray(command, "noShow", "integer[]", rows, r => r.NoShow);
        AddArray(command, "waitSeconds", "bigint[]", rows, r => r.WaitSeconds);
        AddArray(command, "waitSamples", "integer[]", rows, r => r.WaitSamples);
        AddArray(command, "revenue", "numeric[]", rows, r => r.Revenue);
        AddArray(command, "updatedAt", "timestamptz[]", rows, r => r.UpdatedAt);

        List<ClinicDailyMetrics> updated = new(rows.Count);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            updated.Add(new ClinicDailyMetrics
            {
                ClinicId = reader.GetInt32(0),
                DateUtc = await reader.GetFieldValueAsync<DateOnly>(1, ct),
                CreatedCount = reader.GetInt32(2),
                CheckedInCount = reader.GetInt32(3),
                CompletedCount = reader.GetInt32(4),
                CancelledCount = reader.GetInt32(5),
                NoShowCount = reader.GetInt32(6),
                TotalWaitSeconds = reader.GetInt64(7),
                WaitSampleCount = reader.GetInt32(8),
                ConfirmedRevenue = reader.GetDecimal(9),
                UpdatedAtUtc = await reader.GetFieldValueAsync<DateTimeOffset>(10, ct),
            });
        }

        return updated;
    }

    private static void AddArray<T>(
        NpgsqlCommand command,
        string name,
        string dataTypeName,
        List<Totals> rows,
        Func<Totals, T> column
    ) =>
        command.Parameters.Add(new NpgsqlParameter<T[]>(name, [.. rows.Select(column)]) { DataTypeName = dataTypeName });

    private sealed class Totals(int clinicId, DateOnly dateUtc)
    {
        public int ClinicId => clinicId;
        public DateOnly DateUtc => dateUtc;
        public int Created { get; private set; }
        public int CheckedIn { get; private set; }
        public int Completed { get; private set; }
        public int Cancelled { get; private set; }
        public int NoShow { get; private set; }
        public long WaitSeconds { get; private set; }
        public int WaitSamples { get; private set; }
        public decimal Revenue { get; private set; }
        public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.MinValue;

        public void Add(BookingEvent bookingEvent)
        {
            switch (bookingEvent.EventType)
            {
                case BookingEventTypes.Created:
                    Created++;
                    break;
                case BookingEventTypes.CheckedIn:
                    CheckedIn++;
                    break;
                case BookingEventTypes.ConsultationStarted when bookingEvent.WaitTimeSeconds is { } wait:
                    WaitSeconds += wait;
                    WaitSamples++;
                    break;
                case BookingEventTypes.Completed:
                    Completed++;
                    Revenue += bookingEvent.FeeTotal ?? 0m;
                    break;
                case BookingEventTypes.Cancelled:
                    Cancelled++;
                    break;
                case BookingEventTypes.NoShow:
                    NoShow++;
                    break;
                default:
                    // Only a consultation without a check-in time lands here. BookingEventReader rejects unknown types.
                    break;
            }

            if (bookingEvent.OccurredAtUtc > UpdatedAt)
            {
                UpdatedAt = bookingEvent.OccurredAtUtc;
            }
        }
    }
}
