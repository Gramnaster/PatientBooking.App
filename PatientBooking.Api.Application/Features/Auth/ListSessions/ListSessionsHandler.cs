using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.ListSessions;

// Metadata only (Id, CreatedAt, ExpiresAt) - never the token or hash, same never returning a password hash.
// Scoped to the caller's own "sub" claim, not a route parameter, so no way to list another user's sessions.
public sealed class ListSessionsHandler(
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    TimeProvider clock
)
{
    public async Task<Outcome<IEnumerable<RefreshTokenSessionDto>>> HandleAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var sessions = await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == currentUser.UserId && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .OrderByDescending(t => t.CreatedAtUtc)
            .Select(
                t => new RefreshTokenSessionDto
                {
                    Id = t.Id,
                    CreatedAtUtc = t.CreatedAtUtc,
                    ExpiresAtUtc = t.ExpiresAtUtc,
                }
            )
            .ToListAsync(ct);

        return new Success<IEnumerable<RefreshTokenSessionDto>>(sessions);
    }
}
