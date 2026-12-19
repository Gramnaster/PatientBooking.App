using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// JWT access tokens, 2FA pending tokens, and refresh-token rows for every sign-in slice.
public sealed class TokenIssuer(
    IPatientBookingDbContext patientBookingDbContext,
    IOptions<JwtSettings> jwtOptions,
    ILoginNotificationSender loginNotificationSender,
    TimeProvider clock
)
{
    private const int PendingTokenMinutes = 5;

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
        claims.Add(new Claim(ClaimTypes.Role, role));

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

    // No roles / email claims - this token proves "password already checked for this userId" and
    // nothing else, so the 2FA login slice only trusts its "sub" claim
    public string CreatePendingToken(ApplicationUser user)
    {
        List<Claim> claims =
        [
            new Claim(JwtRegisteredClaimNames.Sub, user.Id),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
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

    // Null when the pending token is forged, expired, or missing its subject.
    public async Task<string?> ValidatePendingTokenAsync(string pendingToken, CancellationToken ct)
    {
        try
        {
            // Try to validate pending token's signature/issuer/audience/lifetime the same way JwtBearer would
            // Forged or expired token fails here before ever touching a user record
            TokenValidationParameters validationParameters = new()
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtOptions.Value.Issuer,
                ValidAudience = PendingAudience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Value.Key)),
                ClockSkew = TimeSpan.Zero,
            };

            TokenValidationResult validationResult = await new JsonWebTokenHandler().ValidateTokenAsync(
                pendingToken,
                validationParameters
            );
            if (!validationResult.IsValid)
            {
                throw validationResult.Exception ?? new SecurityTokenException("Pending token failed validation.");
            }

            return validationResult.ClaimsIdentity.FindFirst(
                JwtRegisteredClaimNames.Sub
            )?.Value ?? validationResult.ClaimsIdentity.FindFirst(ClaimTypes.NameIdentifier)?.Value ??
                throw new SecurityTokenException("Pending token is missing a subject claim.");
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }

    public RefreshToken IssueRefreshToken(string userId, string rawToken, DateTimeOffset sessionExpiresAtUtc) =>
        RefreshToken.Issue(
            userId,
            RefreshTokenSecrets.HashToken(rawToken),
            clock.GetUtcNow(),
            TimeSpan.FromDays(jwtOptions.Value.RefreshTokenDurationInDays),
            sessionExpiresAtUtc
        );

    // Fresh session: access token, a refresh token starting a new absolute window, and a login notification.
    public async Task<LoginResponseDto> IssueTokenPairAsync(
        ApplicationUser user,
        string ipAddress,
        CancellationToken ct
    )
    {
        var accessToken = await CreateAccessTokenAsync(user, ct);
        var rawRefreshToken = RefreshTokenSecrets.GenerateRawToken();

        var sessionExpiresAtUtc = clock.GetUtcNow().AddDays(jwtOptions.Value.AbsoluteRefreshSessionDurationInDays);
        patientBookingDbContext.RefreshTokens.Add(IssueRefreshToken(user.Id, rawRefreshToken, sessionExpiresAtUtc));
        await patientBookingDbContext.SaveChangesAsync(ct);

        await loginNotificationSender.SendLoginNotificationAsync(user, ipAddress, clock.GetUtcNow(), ct);

        return new LoginResponseDto { Token = accessToken, RefreshToken = rawRefreshToken };
    }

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
