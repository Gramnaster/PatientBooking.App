using Npgsql;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence;

internal sealed class ClinicAnalyticsReadStore(NpgsqlDataSource dataSource) : IClinicAnalyticsReadStore
{
    private const int CommandTimeoutSeconds = 30;

    public async Task<IReadOnlyList<ClinicDailyMetrics>> GetDaysAsync(
        int clinicId,
        DateOnly firstDay,
        DateOnly lastDay,
        CancellationToken ct
    )
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct);

        // A primary key range scan. Kept inline because ArchitectureTests only scans SQL literals passed straight to the command.
        await using var command = new NpgsqlCommand(
            """
            SELECT "DateUtc", "CreatedCount", "CheckedInCount", "CompletedCount", "CancelledCount", "NoShowCount",
                   "TotalWaitSeconds", "WaitSampleCount", "ConfirmedRevenue", "UpdatedAtUtc"
            FROM "ClinicDailyMetrics"
            WHERE "ClinicId" = @clinicId AND "DateUtc" BETWEEN @firstDay AND @lastDay
            ORDER BY "DateUtc"
            """,
            connection
        )
        { CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new NpgsqlParameter<int>("clinicId", clinicId));
        command.Parameters.Add(new NpgsqlParameter<DateOnly>("firstDay", firstDay));
        command.Parameters.Add(new NpgsqlParameter<DateOnly>("lastDay", lastDay));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);

        List<ClinicDailyMetrics> days = [];
        while (await reader.ReadAsync(ct))
        {
            days.Add(new ClinicDailyMetrics
            {
                ClinicId = clinicId,
                DateUtc = await reader.GetFieldValueAsync<DateOnly>(0, ct),
                CreatedCount = reader.GetInt32(1),
                CheckedInCount = reader.GetInt32(2),
                CompletedCount = reader.GetInt32(3),
                CancelledCount = reader.GetInt32(4),
                NoShowCount = reader.GetInt32(5),
                TotalWaitSeconds = reader.GetInt64(6),
                WaitSampleCount = reader.GetInt32(7),
                ConfirmedRevenue = reader.GetDecimal(8),
                UpdatedAtUtc = await reader.GetFieldValueAsync<DateTimeOffset>(9, ct),
            });
        }

        return days;
    }
}
