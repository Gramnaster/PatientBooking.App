using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.RevokeSession;

// Look up excludes other user's rows, so a sessionId belonging to someone else 404s here
// rather than reaching an ownership check
public sealed class RevokeSessionHandler(
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    IUserConnectionRevoker connectionRevoker,
    TimeProvider clock
)
{
    public async Task<Outcome> HandleAsync(int sessionId, CancellationToken ct)
    {
        var session = await patientBookingDbContext.RefreshTokens.FirstOrDefaultAsync(
            t => t.Id == sessionId && t.UserId == currentUser.UserId,
            ct
        );

        if (session is null)
        {
            return AuthErrors.SessionNotFound;
        }

        if (session.RevokedAtUtc is null)
        {
            session.Revoke(clock.GetUtcNow());
            await patientBookingDbContext.SaveChangesAsync(ct);
            await connectionRevoker.RevokeUserConnectionsAsync(session.UserId, CancellationToken.None);
        }

        return Success.Instance;
    }
}
