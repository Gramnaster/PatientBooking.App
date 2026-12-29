using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// JWT access tokens, 2FA pending tokens, and refresh-token rows for every sign-in slice.
public sealed class TokenIssuer(
    IPatientBookingDbContext patientBookingDbContext,
    IOptions<JwtSettings> jwtOptions,
    ILoginNotificationSender loginNotificationSender,
    RefreshTokenRevoker refreshTokenRevoker,
    TimeProvider clock
)
{
    private const int PendingTokenMinutes = 5;
    private const string StampHashClaim = "stamp_hash";

    private string PendingAudience => $"{jwtOptions.Value.Audience}:2fa-pending";

    public async Task<string> CreateAccessTokenAsync(ApplicationUser user, CancellationToken ct)
    {
        List<Claim> claims =
        [
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.Email, user.Email!),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Name, $"{user.FirstName} {user.LastName}"),
        ];

        // Single claim, not a list - roles are mutually exclusive by construction
        // (One profile table row per user), so there's no Select/Union over a role list
        // The way the IdentityRole version above needs
        var role = await ResolveRoleAsync(user.Id, ct);
        claims.Add(new Claim(AuthClaimTypes.Role, role));

        // Same key material Program.cs' JwtBearer setup validates against -
        // a mismatch here signs tokens that authenticate nowhere
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Value.Key));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        SecurityTokenDescriptor tokenDescriptor = new()
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = jwtOptions.Value.Issuer,
            Audience = jwtOptions.Value.Audience,
            Expires = clock.GetUtcNow().UtcDateTime.AddMinutes(jwtOptions.Value.DurationInMinutes),
            SigningCredentials = credentials,
        };

        return new JsonWebTokenHandler().CreateToken(tokenDescriptor);
    }

    // The first factor passed but the second is still owed, so no session tokens yet.
    public LoginResponseDto CreateTwoFactorChallenge(ApplicationUser user) =>
        new() { RequiresTwoFactor = true, PendingToken = CreatePendingToken(user) };

    // No roles / email claims - this token proves "first factor (password or Google) passed for this userId"
    // and nothing else, so the 2FA login slice only trusts its "sub" claim and the stamp hash that binds it
    private string CreatePendingToken(ApplicationUser user)
    {
        List<Claim> claims =
        [
            new Claim(JwtRegisteredClaimNames.Sub, user.Id),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            // Hashed, because a JWT payload is readable and the raw stamp keys Identity's tokens.
            new Claim(StampHashClaim, HashStamp(user.SecurityStamp!)),
        ];

        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Value.Key));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        SecurityTokenDescriptor tokenDescriptor = new()
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = jwtOptions.Value.Issuer,
            Audience = PendingAudience,
            Expires = clock.GetUtcNow().UtcDateTime.AddMinutes(PendingTokenMinutes),
            SigningCredentials = credentials,
        };

        return new JsonWebTokenHandler().CreateToken(tokenDescriptor);
    }

    // Null when the pending token is forged, expired, or missing its subject or stamp hash.
    public async Task<(string UserId, string StampHash)?> ValidatePendingTokenAsync(
        string pendingToken,
        CancellationToken ct
    )
    {
        // Validates signature/issuer/audience/lifetime the same way JwtBearer would; a forged or expired token fails before any user lookup.
        TokenValidationParameters validationParameters = new()
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidIssuer = jwtOptions.Value.Issuer,
            ValidAudience = PendingAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Value.Key)),
            ClockSkew = TimeSpan.Zero,
        };

        // Raw claim names, matching the JwtBearer setup in Program.cs. Malformed input yields IsValid false, not an exception.
        TokenValidationResult validationResult = await new JsonWebTokenHandler
        {
            MapInboundClaims = false
        }.ValidateTokenAsync(pendingToken, validationParameters);

        if (!validationResult.IsValid)
        {
            return null;
        }

        var userId = validationResult.ClaimsIdentity.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        var stampHash = validationResult.ClaimsIdentity.FindFirst(StampHashClaim)?.Value;
        return userId is null || stampHash is null ? null : (userId, stampHash);
    }

    // False once a password reset, 2FA change, or deletion has replaced the stamp the first factor saw.
    public static bool MatchesStamp(ApplicationUser user, string stampHash) =>
        user.SecurityStamp is { } stamp && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(HashStamp(stamp)),
            Encoding.UTF8.GetBytes(stampHash)
        );

    public RefreshToken IssueRefreshToken(string userId, string rawToken, DateTimeOffset sessionExpiresAtUtc) =>
        RefreshToken.Issue(
            userId,
            RefreshTokenSecrets.HashToken(rawToken),
            clock.GetUtcNow(),
            TimeSpan.FromDays(jwtOptions.Value.RefreshTokenDurationInDays),
            sessionExpiresAtUtc
        );

    // Fresh session: access token, a refresh token starting a new absolute window, and a login notification.
    public async Task<Outcome<LoginResponseDto>> IssueTokenPairAsync(
        ApplicationUser user,
        string ipAddress,
        CancellationToken ct
    )
    {
        var rawRefreshToken = RefreshTokenSecrets.GenerateRawToken();
        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        // A reset, 2FA change, or deletion since the credential check already revoked every session.
        var liveStamp = await refreshTokenRevoker.LockUserSessionsAsync(user.Id, ct);
        if (liveStamp is null || !string.Equals(liveStamp, user.SecurityStamp, StringComparison.Ordinal))
        {
            return AuthErrors.InvalidCredentials;
        }

        // After the check, because a deleted employee has no role left to resolve.
        var accessToken = await CreateAccessTokenAsync(user, ct);
        var sessionExpiresAtUtc = clock.GetUtcNow().AddDays(jwtOptions.Value.AbsoluteRefreshSessionDurationInDays);
        patientBookingDbContext.RefreshTokens.Add(IssueRefreshToken(user.Id, rawRefreshToken, sessionExpiresAtUtc));
        await patientBookingDbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // After the commit, so SMTP never holds the user lock.
        await loginNotificationSender.SendLoginNotificationAsync(user, ipAddress, clock.GetUtcNow(), ct);

        return new Success<LoginResponseDto>(new LoginResponseDto
        {
            Token = accessToken,
            RefreshToken = rawRefreshToken
        });
    }

    private static string HashStamp(string securityStamp) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp)));

    private async Task<string> ResolveRoleAsync(string userId, CancellationToken ct)
    {
        if (await patientBookingDbContext.Admins.AnyAsync(a => a.UserId == userId, ct))
            return "Admin";
        if (await patientBookingDbContext.Employees.AnyAsync(e => e.UserId == userId && e.DeletedAtUtc == null, ct))
            return "Employee";
        if (await patientBookingDbContext.Patients.AnyAsync(p => p.UserId == userId, ct))
            return "Patient";

        throw new InvalidOperationException($"User {userId} has no associated role profile.");
    }
}
