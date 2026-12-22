using Npgsql;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Infrastructure.Persistence;

internal sealed class ClinicBoardReadStore(NpgsqlDataSource dataSource) : IClinicBoardReadStore
{
    private const int CommandTimeoutSeconds = 30;

    public async Task<IReadOnlyList<ClinicBoardSlotDto>> GetSlotsAsync(
        int clinicId,
        DateOnly boardDate,
        CancellationToken ct
    )
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct);

        // One statement, one round trip. The CheckedIn partition numbers the waiting queue from 1.
        // Kept inline because ArchitectureTests only scans SQL literals passed straight to the command.
        await using var command = new NpgsqlCommand(
            """
            SELECT b."Id", b."BookingNumber", b."Status", b."AppointmentStartUtc", b."AppointmentEndUtc",
                   b."CheckedInAtUtc", b."ConsultationStartedAtUtc", b."CompletedAtUtc",
                   CASE WHEN b."Status" = 'CheckedIn'
                        THEN row_number() OVER (PARTITION BY (b."Status" = 'CheckedIn') ORDER BY b."CheckedInAtUtc", b."Id")
                   END AS "QueuePosition"
            FROM "Bookings" b
            WHERE b."ClinicId" = @clinicId AND b."AppointmentDateUtc" = @date AND b."DeletedAtUtc" IS NULL
            ORDER BY b."AppointmentStartUtc", b."Id"
            """,
            connection
        )
        { CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new NpgsqlParameter<int>("clinicId", clinicId));
        command.Parameters.Add(new NpgsqlParameter<DateOnly>("date", boardDate));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);

        List<ClinicBoardSlotDto> slots = [];
        while (await reader.ReadAsync(ct))
        {
            slots.Add(await ReadSlotAsync(reader, ct));
        }

        return slots;
    }

    private static async Task<ClinicBoardSlotDto> ReadSlotAsync(NpgsqlDataReader reader, CancellationToken ct) =>
        new(
            reader.GetInt32(0),
            reader.GetString(1),
            // The column stores the BookingStatus enum name.
            Enum.Parse<BookingStatus>(reader.GetString(2)),
            await reader.GetFieldValueAsync<DateTimeOffset>(3, ct),
            await reader.GetFieldValueAsync<DateTimeOffset>(4, ct),
            await ReadInstantAsync(reader, 5, ct),
            await ReadInstantAsync(reader, 6, ct),
            await ReadInstantAsync(reader, 7, ct),
            await reader.IsDBNullAsync(8, ct) ? null : (int)reader.GetInt64(8)
        );

    private static async Task<DateTimeOffset?> ReadInstantAsync(
        NpgsqlDataReader reader,
        int ordinal,
        CancellationToken ct
    ) => await reader.IsDBNullAsync(ordinal, ct) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(ordinal, ct);
}
