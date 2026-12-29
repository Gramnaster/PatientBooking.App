using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PatientBooking.Api.Application.Abstractions.Persistence;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Ends every live session of one user: refresh-token reuse, rotation races, and account deletion.
public sealed class RefreshTokenRevoker(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public async Task RevokeAllActiveAsync(string userId, CancellationToken ct)
    {
        // Join the caller's transaction, or own one so the user lock lasts until the update commits.
        await using IDbContextTransaction? ownTransaction = patientBookingDbContext.Database.CurrentTransaction is null
            ? await patientBookingDbContext.Database.BeginTransactionAsync(ct)
            : null;

        // Its own statement, so the update's READ COMMITTED snapshot includes a rotation the lock waited for.
        await LockUserSessionsAsync(userId, ct);

        // Set-based and idempotent: concurrent losers must not trip the xmin check and surface as a 409.
        var now = clock.GetUtcNow();
        await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);

        if (ownTransaction is not null)
        {
            await ownTransaction.CommitAsync(ct);
        }
    }

    // Ends one login session: the given token, or the live one a rotation has since put in its place.
    public async Task<bool> RevokeSessionAsync(string userId, int tokenId, CancellationToken ct)
    {
        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);
        await LockUserSessionsAsync(userId, ct);

        var now = clock.GetUtcNow();
        var revoked = await patientBookingDbContext.Database.ExecuteSqlAsync(
            $"""
            WITH RECURSIVE "Chain" AS (
                SELECT "Id", "ReplacedByTokenHash" FROM "RefreshTokens" WHERE "Id" = {tokenId} AND "UserId" = {userId}
                UNION
                SELECT "T"."Id", "T"."ReplacedByTokenHash"
                FROM "RefreshTokens" AS "T"
                JOIN "Chain" AS "C" ON "T"."TokenHash" = "C"."ReplacedByTokenHash"
                WHERE "T"."UserId" = {userId}
            )
            UPDATE "RefreshTokens" SET "RevokedAtUtc" = {now}
            WHERE "Id" IN (SELECT "Id" FROM "Chain") AND "RevokedAtUtc" IS NULL
            """,
            ct
        );
        await transaction.CommitAsync(ct);
        return revoked > 0;
    }

    // Lock order is user row, then token rows: 2FA changes and password reset already update the user first.
    internal async Task<string?> LockUserSessionsAsync(string userId, CancellationToken ct)
    {
        Debug.Assert(patientBookingDbContext.Database.CurrentTransaction is not null);
        // Returns the live user's security stamp. CASE, not WHERE, so a soft-deleted row is still locked.
        List<string?> stamps = await patientBookingDbContext
            .Database
            .SqlQuery<string?>(
                $"""SELECT CASE WHEN "DeletedAtUtc" IS NULL THEN "SecurityStamp" END AS "Value" FROM "AspNetUsers" WHERE "Id" = {userId} FOR NO KEY UPDATE"""
            )
            .ToListAsync(ct);
        return stamps is [var stamp] ? stamp : null;
    }
}
