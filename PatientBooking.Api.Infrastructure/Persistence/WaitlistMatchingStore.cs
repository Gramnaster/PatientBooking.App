using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class WaitlistMatchingStore(PatientBookingDbContext db) : IWaitlistMatchingStore
{
    // A concurrent duplicate waits here for the first claim to commit or roll back.
    public async Task<bool> TryClaimMessageAsync(
        Guid messageId,
        string consumerName,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "InboxMessageConsumers" ("MessageId", "ConsumerName", "ProcessedAtUtc")
            VALUES ({messageId}, {consumerName}, {now})
            ON CONFLICT DO NOTHING
            """,
            ct
        ) == 1;

    public Task LockClinicDateAsync(int clinicId, DateOnly dateUtc, CancellationToken ct)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"waitlist:{clinicId}:{dateUtc:yyyy-MM-dd}");

        // Transaction-level only: NoResetOnClose would leak a session-level lock into the pool.
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    // Raw SQL skips LINQ translation, so these predicates spell out the stored status names.
    public async Task<bool> HasOverlappingBookingOrOfferAsync(
        int clinicId,
        DateTimeOffset slotStartUtc,
        DateTimeOffset slotEndUtc,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        List<bool> result = await db
            .Database
            .SqlQuery<bool>(
                $"""
                SELECT (
                    EXISTS (
                        SELECT 1 FROM "Bookings"
                        WHERE "ClinicId" = {clinicId} AND "DeletedAtUtc" IS NULL AND "Status" <> 'NoShow'
                          AND "AppointmentStartUtc" < {slotEndUtc} AND "AppointmentEndUtc" > {slotStartUtc}
                    )
                    OR EXISTS (
                        SELECT 1 FROM "WaitlistEntries"
                        WHERE "ClinicId" = {clinicId} AND "Status" = 'Offered' AND "OfferExpiresAtUtc" > {now}
                          AND "OfferedSlotStartUtc" < {slotEndUtc} AND "OfferedSlotEndUtc" > {slotStartUtc}
                    )
                ) AS "Value"
                """
            )
            .ToListAsync(ct);
        return result is [true];
    }

    public async Task<WaitlistEntry?> FindOldestWaitingAsync(
        int clinicId,
        DateOnly dateUtc,
        int maxDurationMinutes,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // SKIP LOCKED passes over an entry its patient is leaving at this moment.
        List<int> ids = await db
            .Database
            .SqlQuery<int>(
                $"""
                SELECT "W"."Id" AS "Value"
                FROM "WaitlistEntries" AS "W"
                INNER JOIN "Patients" p ON p."Id" = "W"."PatientId"
                INNER JOIN "AspNetUsers" u ON u."Id" = p."UserId"
                WHERE "W"."Status" = 'Waiting' AND "W"."ClinicId" = {clinicId} AND "W"."PreferredDateUtc" = {dateUtc}
                  AND "W"."DurationMinutes" <= {maxDurationMinutes}
                  AND p."DeletedAtUtc" IS NULL AND u."DeletedAtUtc" IS NULL
                  AND (u."LockoutEnd" IS NULL OR u."LockoutEnd" <= {now})
                ORDER BY "W"."CreatedAtUtc", "W"."Id"
                LIMIT 1
                FOR UPDATE OF "W" SKIP LOCKED
                """
            )
            .ToListAsync(ct);
        if (ids is not [var id])
        {
            return null;
        }

        // The row lock is held by now, so this read and its concurrency token stay current until commit.
        return await db.WaitlistEntries.SingleAsync(e => e.Id == id, ct); // cwm:ignore AP010 tracked for update
    }
}
