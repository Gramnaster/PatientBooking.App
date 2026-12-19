using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests.Domain;

public sealed class RefreshTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Issue_SlidingLifetimeBeyondSessionCap_ExpiresAtSessionCap()
    {
        DateTimeOffset sessionEnd = Now.AddDays(3);

        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), sessionEnd);

        Assert.Equal(sessionEnd, token.ExpiresAtUtc);
        Assert.Equal(sessionEnd, token.SessionExpiresAtUtc);
        Assert.Equal(Now, token.CreatedAtUtc);
    }

    [Fact]
    public void Issue_SlidingLifetimeInsideSessionCap_ExpiresAfterSlidingLifetime()
    {
        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), Now.AddDays(30));

        Assert.Equal(Now.AddDays(7), token.ExpiresAtUtc);
    }

    [Fact]
    public void IsActive_BeforeExpiryAndSessionCap_ReturnsTrue()
    {
        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), Now.AddDays(30));

        Assert.True(token.IsActive(Now.AddDays(6)));
    }

    [Fact]
    public void IsActive_AtExpiry_ReturnsFalse()
    {
        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), Now.AddDays(30));

        Assert.False(token.IsActive(Now.AddDays(7)));
    }

    [Fact]
    public void IsActive_SessionCapPassedBeforeTokenExpiry_ReturnsFalse()
    {
        RefreshToken token = new()
        {
            UserId = "user-1",
            TokenHash = "hash",
            ExpiresAtUtc = Now.AddDays(1),
            SessionExpiresAtUtc = Now.AddMinutes(-1),
        };

        Assert.False(token.IsActive(Now));
    }

    [Fact]
    public void IsActive_LegacyRowWithoutSessionCap_ActiveUntilItsOwnExpiry()
    {
        RefreshToken token = new() { UserId = "user-1", TokenHash = "hash", ExpiresAtUtc = Now.AddDays(1) };

        Assert.True(token.IsActive(Now));
        Assert.False(token.IsActive(Now.AddDays(1)));
    }

    [Fact]
    public void Revoke_ActiveToken_RecordsTimeAndReplacementAndDeactivates()
    {
        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), Now.AddDays(30));

        token.Revoke(Now, "replacement-hash");

        Assert.Equal(Now, token.RevokedAtUtc);
        Assert.Equal("replacement-hash", token.ReplacedByTokenHash);
        Assert.False(token.IsActive(Now));
    }

    [Fact]
    public void Revoke_AlreadyRevoked_KeepsFirstRevocation()
    {
        RefreshToken token = RefreshToken.Issue("user-1", "hash", Now, TimeSpan.FromDays(7), Now.AddDays(30));
        token.Revoke(Now, "first-replacement");

        token.Revoke(Now.AddHours(1), "second-replacement");

        Assert.Equal(Now, token.RevokedAtUtc);
        Assert.Equal("first-replacement", token.ReplacedByTokenHash);
    }
}
