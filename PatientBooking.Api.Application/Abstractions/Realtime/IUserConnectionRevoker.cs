namespace PatientBooking.Api.Application.Abstractions.Realtime;

// Drops a user's live connections after their access changed.
public interface IUserConnectionRevoker
{
    // Runs after a committed write, so implementations must not throw.
    ValueTask RevokeUserConnectionsAsync(string userId, CancellationToken ct);
}
