using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Auth.RefreshSession;

// Rotates a refresh token. Reuse of a revoked token or a lost rotation race revokes the whole session.
public sealed class RefreshSessionHandler(
    IPatientBookingDbContext patientBookingDbContext,
    TokenIssuer tokenIssuer,
    RefreshTokenRevoker refreshTokenRevoker,
    IOptions<JwtSettings> jwtOptions,
    TimeProvider clock,
    ILogger<RefreshSessionHandler> logger
)
{
    public async Task<Outcome<LoginResponseDto>> HandleAsync(string refreshToken, CancellationToken ct)
    {
        var tokenHash = RefreshTokenSecrets.HashToken(refreshToken);
        var existing = await patientBookingDbContext
            .RefreshTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

        if (existing is null || existing.User is null)
        {
            return AuthErrors.InvalidRefreshToken;
        }

        if (existing.RevokedAtUtc is not null)
        {
            logger.RefreshTokenReuseDetected(existing.UserId);
            await refreshTokenRevoker.RevokeAllActiveAsync(existing.UserId, ct);
            return AuthErrors.InvalidRefreshToken;
        }

        // Inactive covers expiry and the absolute session cap.
        var now = clock.GetUtcNow();
        if (!existing.IsActive(now) || existing.User.DeletedAtUtc is not null)
        {
            return AuthErrors.InvalidRefreshToken;
        }

        // Rows issued before the cap start their absolute window at their first rotation.
        var sessionExpiresAtUtc = existing.SessionExpiresAtUtc ?? now.AddDays(
            jwtOptions.Value.AbsoluteRefreshSessionDurationInDays
        );
        if (sessionExpiresAtUtc <= now)
        {
            return AuthErrors.InvalidRefreshToken;
        }

        var rawReplacement = RefreshTokenSecrets.GenerateRawToken();
        var replacement = tokenIssuer.IssueRefreshToken(existing.UserId, rawReplacement, sessionExpiresAtUtc);

        existing.Revoke(now, replacement.TokenHash);
        patientBookingDbContext.RefreshTokens.Add(replacement);

        var accessToken = await tokenIssuer.CreateAccessTokenAsync(existing.User, ct);

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // After exception, `existing` is still tracked as `Modified` with its original `RowVersion` snapshot
            patientBookingDbContext.ChangeTracker.Clear();
            await refreshTokenRevoker.RevokeAllActiveAsync(existing.UserId, ct);
            return AuthErrors.InvalidRefreshToken;
        }

        return new Success<LoginResponseDto>(new LoginResponseDto
        {
            Token = accessToken,
            RefreshToken = rawReplacement,
        });
    }
}
