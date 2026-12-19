using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.Logout;

// Idempotent. Revoking an unknown or already-revoked token still reports Success, so a client
// retrying logout (e.g., after a dropped response) doesn't get an error for something true.
public sealed class LogoutHandler(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public async Task<Outcome> HandleAsync(string refreshToken, CancellationToken ct)
    {
        var tokenHash = RefreshTokenSecrets.HashToken(refreshToken);
        var existing = await patientBookingDbContext.RefreshTokens.FirstOrDefaultAsync(
            t => t.TokenHash == tokenHash,
            ct
        );

        if (existing is not null && existing.RevokedAtUtc is null)
        {
            existing.Revoke(clock.GetUtcNow());
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        return Success.Instance;
    }
}
