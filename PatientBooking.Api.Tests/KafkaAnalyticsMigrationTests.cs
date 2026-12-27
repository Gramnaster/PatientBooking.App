using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The analytics read model migration, on its own database so the shared one keeps its schema.
[Collection(BookingEndpointCollection.Name)]
public sealed class KafkaAnalyticsMigrationTests(BookingEndpointTestFixture fixture)
{
    private const string Previous = "20261222160124_AddWaitlistAndWorkflowOutbox";
    private const string Current = "20261224123005_AddKafkaAnalyticsReadModels";

    private const string PendingIndexes = """
        SELECT string_agg(indexdef, ';') FROM pg_indexes
        WHERE tablename = 'OutboxMessages' AND indexdef LIKE '%"DispatchedAtUtc" IS NULL%'
        """;

    private const string AnalyticsColumns = """
        SELECT string_agg(table_name || '.' || column_name || ' ' || data_type, ',' ORDER BY table_name, ordinal_position)
        FROM information_schema.columns WHERE table_name IN ('ClinicDailyMetrics', 'ProcessedKafkaEvents')
        """;

    private const string ForeignKeysAndIdentities = """
        SELECT ((SELECT count(*) FROM pg_constraint
                 WHERE contype = 'f' AND conrelid::regclass::text IN ('"ClinicDailyMetrics"', '"ProcessedKafkaEvents"'))
              + (SELECT count(*) FROM information_schema.columns
                 WHERE table_name IN ('ClinicDailyMetrics', 'ProcessedKafkaEvents') AND is_identity = 'YES'))::text
        """;

    // 20000 waiting Kafka rows, all older than the 20 RabbitMQ rows behind them.
    private const string SeedBacklog = """
        INSERT INTO "OutboxMessages"
            ("Id", "Transport", "Destination", "MessageKey", "EventType", "SchemaVersion", "Payload", "CreatedAtUtc", "DispatchAttempts")
        SELECT gen_random_uuid(), CASE WHEN n <= 20000 THEN 'Kafka' ELSE 'RabbitMq' END, 'd', 'k', 'e', 1, '{}',
               now() + n * interval '1 second', 0
        FROM generate_series(1, 20020) n
        """;

    [Fact]
    public async Task Migration_UpDownUpWithOutboxRows_KeepsRowsAndSwapsThePendingIndex()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using NpgsqlDataSource dataSource = await fixture.CreateEmptyDatabaseAsync(ct);
        await using PatientBookingDbContext db = BookingEndpointTestFixture.CreateRawDbContext(dataSource);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous, ct);
        await ExecuteAsync(dataSource, SeedBacklog, ct);

        await migrator.MigrateAsync(Current, ct);

        string upIndex = await ScalarAsync(dataSource, PendingIndexes, ct);
        Assert.Contains("""("Transport", "CreatedAtUtc")""", upIndex, StringComparison.Ordinal);
        Assert.DoesNotContain("IX_OutboxMessages_CreatedAtUtc", upIndex, StringComparison.Ordinal);
        Assert.Equal("0", await ScalarAsync(dataSource, ForeignKeysAndIdentities, ct));
        Assert.Equal(
            "ClinicDailyMetrics.ClinicId integer,ClinicDailyMetrics.DateUtc date,"
                + "ClinicDailyMetrics.CreatedCount integer,ClinicDailyMetrics.CheckedInCount integer,"
                + "ClinicDailyMetrics.CompletedCount integer,ClinicDailyMetrics.CancelledCount integer,"
                + "ClinicDailyMetrics.NoShowCount integer,ClinicDailyMetrics.TotalWaitSeconds bigint,"
                + "ClinicDailyMetrics.WaitSampleCount integer,ClinicDailyMetrics.ConfirmedRevenue numeric,"
                + "ClinicDailyMetrics.UpdatedAtUtc timestamp with time zone,"
                + "ProcessedKafkaEvents.ConsumerGroup character varying,ProcessedKafkaEvents.EventId uuid,"
                + "ProcessedKafkaEvents.ProcessedAtUtc timestamp with time zone",
            await ScalarAsync(dataSource, AnalyticsColumns, ct)
        );

        // Each relay reads only its own rows, however many the other transport has waiting.
        await ExecuteAsync(dataSource, "ANALYZE \"OutboxMessages\"", ct);
        foreach (string transport in (string[])["RabbitMq", "Kafka"])
        {
            string plan = await PlanClaimAsync(dataSource, transport, ct);
            TestContext.Current.TestOutputHelper?.WriteLine(plan);
            Assert.Contains("IX_OutboxMessages_Transport_CreatedAtUtc", plan, StringComparison.Ordinal);
            Assert.Contains($"Index Cond: ((\"Transport\")::text = '{transport}'::text)", plan, StringComparison.Ordinal);
        }

        await migrator.MigrateAsync(Previous, ct);

        string downIndex = await ScalarAsync(dataSource, PendingIndexes, ct);
        Assert.Contains("IX_OutboxMessages_CreatedAtUtc", downIndex, StringComparison.Ordinal);
        Assert.DoesNotContain("Transport", downIndex, StringComparison.Ordinal);
        Assert.Empty(await ScalarAsync(dataSource, AnalyticsColumns, ct));

        await migrator.MigrateAsync(Current, ct);

        Assert.Equal(upIndex, await ScalarAsync(dataSource, PendingIndexes, ct));
        Assert.Equal("20020", await ScalarAsync(dataSource, "SELECT count(*)::text FROM \"OutboxMessages\"", ct));
    }

    private static async Task<string> PlanClaimAsync(NpgsqlDataSource dataSource, string transport, CancellationToken ct)
    {
        string sql = $"""
            EXPLAIN SELECT * FROM "OutboxMessages"
            WHERE "DispatchedAtUtc" IS NULL AND "Transport" = '{transport}'
              AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= now())
            ORDER BY "CreatedAtUtc" LIMIT 20 FOR UPDATE SKIP LOCKED
            """;
#pragma warning disable CA2100 // Two constant transport names.
        await using NpgsqlCommand explain = dataSource.CreateCommand(sql);
#pragma warning restore CA2100
        await using NpgsqlDataReader reader = await explain.ExecuteReaderAsync(ct);
        List<string> lines = [];
        while (await reader.ReadAsync(ct))
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    private static async Task ExecuteAsync(NpgsqlDataSource dataSource, string sql, CancellationToken ct)
    {
#pragma warning disable CA2100 // Constant SQL from this class.
        await using NpgsqlCommand command = dataSource.CreateCommand(sql);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string> ScalarAsync(NpgsqlDataSource dataSource, string sql, CancellationToken ct)
    {
#pragma warning disable CA2100 // Constant SQL from this class.
        await using NpgsqlCommand command = dataSource.CreateCommand(sql);
#pragma warning restore CA2100
        return await command.ExecuteScalarAsync(ct) as string ?? string.Empty;
    }
}
