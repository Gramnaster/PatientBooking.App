using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PatientBooking.Api.Domain;

/// <summary>
/// Persistent refresh token, backing UsersService.RefreshTokenAsync/RevokeRefreshTokenAsync.
/// Only a SHA-256 hash of the token is stored - same as not storing plaintext passwords.
/// </summary>
public class RefreshToken
{
    [Key]
    public int Id { get; init; }

    [Required, MaxLength(450)]
    public required string UserId { get; init; }
    public ApplicationUser? User { get; init; }

    [Required, MaxLength(256)]
    public required string TokenHash { get; init; }

    public DateTimeOffset ExpiresAtUtc { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }

    // End of the login session this token belongs to; rotation never extends it. Null on rows issued before the cap.
    public DateTimeOffset? SessionExpiresAtUtc { get; init; }

    // Null = still active. Set the moment the token is used (rotation) or explicitly logged out.
    public DateTimeOffset? RevokedAtUtc { get; private set; }

    // Points at the row that replaced this one on rotation - audit trail for spotting reuse
    [MaxLength(256)]
    public string? ReplacedByTokenHash { get; private set; }

    [Timestamp]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1819", Justification = "EF Core rowversion concurrency tokens must be byte[].")]
    public byte[] RowVersion { get; set; } = [];

    // Sliding expiry per token, never past the session's absolute end.
    public static RefreshToken Issue(
        string userId,
        string tokenHash,
        DateTimeOffset now,
        TimeSpan slidingLifetime,
        DateTimeOffset sessionExpiresAtUtc
    )
    {
        DateTimeOffset slidingExpiresAtUtc = now + slidingLifetime;
        return new()
        {
            UserId = userId,
            TokenHash = tokenHash,
            CreatedAtUtc = now,
            ExpiresAtUtc = slidingExpiresAtUtc < sessionExpiresAtUtc ? slidingExpiresAtUtc : sessionExpiresAtUtc,
            SessionExpiresAtUtc = sessionExpiresAtUtc,
        };
    }

    // A legacy row with no session cap stays usable until its own expiry; its cap starts at rotation.
    public bool IsActive(DateTimeOffset now) =>
        RevokedAtUtc is null && ExpiresAtUtc > now && (SessionExpiresAtUtc is null || SessionExpiresAtUtc > now);

    // Idempotent: the first revocation time and replacement stay recorded.
    public void Revoke(DateTimeOffset now, string? replacedByTokenHash = null)
    {
        if (RevokedAtUtc is not null)
        {
            return;
        }

        RevokedAtUtc = now;
        ReplacedByTokenHash = replacedByTokenHash;
    }
}
