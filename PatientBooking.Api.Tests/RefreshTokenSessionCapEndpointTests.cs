using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// JwtSettings:AbsoluteRefreshSessionDurationInDays caps a rotated refresh-token chain, counted from its login.
[Collection(BookingEndpointCollection.Name)]
public sealed class RefreshTokenSessionCapEndpointTests(BookingEndpointTestFixture fixture)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task RefreshTokenAsync_SessionPastAbsoluteCap_ReturnsForbidden()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string rawToken = await SeedRefreshTokenAsync(
            expiresAtUtc: now.AddDays(1),
            sessionExpiresAtUtc: now.AddMinutes(-1),
            ct
        );
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = rawToken },
            ct
        );

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task RefreshTokenAsync_InsideSession_ReplacementInheritsAndNeverOutlivesSessionExpiry()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        // timestamptz keeps microseconds, so a 7-digit tick value would never round-trip equal.
        DateTimeOffset utcNow = DateTimeOffset.UtcNow;
        DateTimeOffset now = utcNow.AddTicks(-(utcNow.Ticks % 10));
        DateTimeOffset sessionExpiresAtUtc = now.AddHours(1);
        string rawToken = await SeedRefreshTokenAsync(now.AddDays(1), sessionExpiresAtUtc, ct);
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = rawToken },
            ct
        );

        response.EnsureSuccessStatusCode();
        RefreshToken replacement = await ReadReplacementAsync(response, ct);
        Assert.Equal(sessionExpiresAtUtc, replacement.SessionExpiresAtUtc);
        // Any valid sliding window (at least a day) passes a 1-hour session end, so the session end wins.
        Assert.Equal(sessionExpiresAtUtc, replacement.ExpiresAtUtc);
        Assert.InRange(replacement.CreatedAtUtc, now - Tolerance, now + Tolerance);
    }

    [Fact]
    public async Task RefreshTokenAsync_TokenIssuedBeforeCap_StartsSessionWindowAtRotation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        JwtSettings jwt = fixture.Services.GetRequiredService<IOptions<JwtSettings>>().Value;
        string rawToken = await SeedRefreshTokenAsync(now.AddDays(1), sessionExpiresAtUtc: null, ct);
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = rawToken },
            ct
        );

        response.EnsureSuccessStatusCode();
        RefreshToken replacement = await ReadReplacementAsync(response, ct);
        DateTimeOffset expectedSessionEnd = now.AddDays(jwt.AbsoluteRefreshSessionDurationInDays);
        Assert.NotNull(replacement.SessionExpiresAtUtc);
        Assert.InRange(
            replacement.SessionExpiresAtUtc.Value,
            expectedSessionEnd - Tolerance,
            expectedSessionEnd + Tolerance
        );
        DateTimeOffset expectedSlidingEnd = now.AddDays(jwt.RefreshTokenDurationInDays);
        Assert.InRange(replacement.ExpiresAtUtc, expectedSlidingEnd - Tolerance, expectedSlidingEnd + Tolerance);
    }

    // Mirrors RefreshTokenSecrets' storage format: only the SHA-256 hex of the raw token is persisted.
    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private async Task<string> SeedRefreshTokenAsync(
        DateTimeOffset expiresAtUtc,
        DateTimeOffset? sessionExpiresAtUtc,
        CancellationToken ct
    )
    {
        (HttpClient patientClient, string userId) = await fixture.CreatePatientClientAsync("Session", "Cap", ct);
        patientClient.Dispose();

        string rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = userId,
            TokenHash = HashToken(rawToken),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = expiresAtUtc,
            SessionExpiresAtUtc = sessionExpiresAtUtc,
        });
        await db.SaveChangesAsync(ct);
        return rawToken;
    }

    private async Task<RefreshToken> ReadReplacementAsync(HttpResponseMessage response, CancellationToken ct)
    {
        LoginResponseDto login = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
        Assert.False(string.IsNullOrEmpty(login.RefreshToken));

        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        string replacementHash = HashToken(login.RefreshToken);
        return await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == replacementHash, ct);
    }
}
