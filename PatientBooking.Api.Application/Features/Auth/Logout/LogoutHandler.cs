using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.Logout;

// Idempotent. Revoking an unknown or already-revoked token still reports Success, so a client
// retrying logout (e.g., after a dropped response) doesn't get an error for something true.
public sealed class LogoutHandler(
    IPatientBookingDbContext patientBookingDbContext,
    RefreshTokenRevoker refreshTokenRevoker
)
{
    public async Task<Outcome> HandleAsync(string refreshToken, CancellationToken ct)
    {
        var tokenHash = RefreshTokenSecrets.HashToken(refreshToken);
        var existing = await patientBookingDbContext
            .RefreshTokens
            .AsNoTracking()
            .Where(t => t.TokenHash == tokenHash)
            .Select(t => new { t.Id, t.UserId })
            .FirstOrDefaultAsync(ct);

        if (existing is not null)
        {
            await refreshTokenRevoker.RevokeSessionAsync(existing.UserId, existing.Id, ct);
        }

        return Success.Instance;
    }
}
