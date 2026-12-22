using System.Diagnostics.CodeAnalysis;
using PatientBooking.Api.Application.Abstractions.Realtime;

namespace PatientBooking.Api.Realtime;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class UserConnectionRevoker(
    UserConnectionRegistry registry,
    ValkeyRealtimeBackplaneChannel backplane
) : IUserConnectionRevoker
{
    // Ignores cancellation on purpose: the write that triggered this has already committed.
    public ValueTask RevokeUserConnectionsAsync(string userId, CancellationToken ct)
    {
        registry.AbortUser(userId);
        backplane.PublishRevokeUser(userId);
        return ValueTask.CompletedTask;
    }
}
