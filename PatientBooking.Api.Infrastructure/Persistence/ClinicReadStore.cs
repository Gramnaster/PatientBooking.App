using System.Data;
using Npgsql;
using NpgsqlTypes;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

namespace PatientBooking.Api.Infrastructure.Persistence;

internal sealed class ClinicReadStore(NpgsqlDataSource dataSource) : IClinicReadStore
{
    private const int CommandTimeoutSeconds = 30;

    // One statement, one round trip: the clinic columns repeat per operating-hours row, and the LEFT JOIN keeps a clinic with no hours.
    // Clinic.Name is only selected, never compared, because its nondeterministic collation rejects LIKE and regex.
    private const string ClinicDetailsSql =
        """
        SELECT c."Id", c."Name", c."Address",
               (SELECT count(*) FROM "Bookings" b
                 WHERE b."ClinicId" = c."Id" AND b."DeletedAtUtc" IS NULL AND b."AppointmentStartUtc" >= @nowUtc),
               h."DayOfWeek", h."OpenTime", h."CloseTime"
        FROM "Clinics" c
        LEFT JOIN "ClinicOperatingHours" h ON h."ClinicId" = c."Id"
        WHERE c."Id" = @clinicId AND c."DeletedAtUtc" IS NULL
        """;

    public async Task<ClinicDetailsReadModel?> GetClinicDetailsAsync(
        int clinicId,
        DateTimeOffset nowUtc,
        CancellationToken ct
    )
    {
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(ct);
        await using NpgsqlCommand command = new(ClinicDetailsSql, connection)
        {
            CommandTimeout = CommandTimeoutSeconds
        };
        command.Parameters.Add(new NpgsqlParameter<int>("clinicId", clinicId));
        command.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("nowUtc", nowUtc.ToUniversalTime())
        {
            NpgsqlDbType = NpgsqlDbType.TimestampTz
        });

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct);

        GetClinicDto? clinic = null;
        int upcomingBookingCount = 0;
        List<GetClinicOperatingHoursDto> hours = [];
        while (await reader.ReadAsync(ct))
        {
            if (clinic is null)
            {
                clinic = new GetClinicDto(reader.GetInt32(0), reader.GetString(1), reader.GetString(2));
                upcomingBookingCount = (int)reader.GetInt64(3);
            }

            if (!await reader.IsDBNullAsync(4, ct))
            {
                // The column stores the DayOfWeek enum name.
                TimeOnly? open = await reader.IsDBNullAsync(5, ct)
                    ? null
                    : await reader.GetFieldValueAsync<TimeOnly>(5, ct);
                TimeOnly? close = await reader.IsDBNullAsync(6, ct)
                    ? null
                    : await reader.GetFieldValueAsync<TimeOnly>(6, ct);
                hours.Add(new GetClinicOperatingHoursDto(Enum.Parse<DayOfWeek>(reader.GetString(4)), open, close));
            }
        }

        // Same order as GetOperatingHoursHandler: by the enum value, not the stored name.
        hours.Sort(static (left, right) => left.DayOfWeek.CompareTo(right.DayOfWeek));
        return clinic is null ? null : new ClinicDetailsReadModel(clinic, hours, upcomingBookingCount);
    }
}
