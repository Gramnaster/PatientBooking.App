using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Ends every live session of one user: refresh-token reuse, rotation races, and account deletion.
public sealed class RefreshTokenRevoker(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public Task RevokeAllActiveAsync(string userId, CancellationToken ct)
    {
        // Set-based and idempotent: concurrent losers must not trip the xmin check and surface as a 409.
        var now = clock.GetUtcNow();
        return patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);
    }
}
