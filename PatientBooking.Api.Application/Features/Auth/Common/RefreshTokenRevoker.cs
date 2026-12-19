using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Ends every live session of one user: refresh-token reuse, rotation races, and account deletion.
public sealed class RefreshTokenRevoker(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public async Task RevokeAllActiveAsync(string userId, CancellationToken ct)
    {
        var activeTokens = await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ToListAsync(ct);

        var now = clock.GetUtcNow();
        foreach (var token in activeTokens)
        {
            token.Revoke(now);
        }

        await patientBookingDbContext.SaveChangesAsync(ct);
    }
}
