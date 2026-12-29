using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.RevokeSession;

// Look up excludes other user's rows, so a sessionId belonging to someone else 404s here
// rather than reaching an ownership check
public sealed class RevokeSessionHandler(
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    IUserConnectionRevoker connectionRevoker,
    RefreshTokenRevoker refreshTokenRevoker
)
{
    public async Task<Outcome> HandleAsync(int sessionId, CancellationToken ct)
    {
        var userId = currentUser.UserId;
        if (!await patientBookingDbContext.RefreshTokens.AnyAsync(t => t.Id == sessionId && t.UserId == userId, ct))
        {
            return AuthErrors.SessionNotFound;
        }

        if (await refreshTokenRevoker.RevokeSessionAsync(userId, sessionId, ct))
        {
            await connectionRevoker.RevokeUserConnectionsAsync(userId, CancellationToken.None);
        }

        return Success.Instance;
    }
}
