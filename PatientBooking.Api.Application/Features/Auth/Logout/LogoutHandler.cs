using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.Logout;

// Idempotent. An unknown, already-revoked or another user's token still reports Success, so a client
// retrying logout (e.g., after a dropped response) doesn't get an error for something true.
public sealed class LogoutHandler(
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    RefreshTokenRevoker refreshTokenRevoker
)
{
    public async Task<Outcome> HandleAsync(string refreshToken, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        var tokenHash = RefreshTokenSecrets.HashToken(refreshToken);
        var tokenId = await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.TokenHash == tokenHash && t.UserId == userId)
            .Select(t => (int?)t.Id)
            .FirstOrDefaultAsync(ct);

        if (tokenId is int id)
        {
            await refreshTokenRevoker.RevokeSessionAsync(userId, id, ct);
        }

        return Success.Instance;
    }
}
