using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.SignalR;

namespace PatientBooking.Api.Realtime;

// This instance's live hub connections and board streams; one lock keeps both caps atomic.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class UserConnectionRegistry
{
    public const int MaxConnectionsPerUser = 5;
    public const int MaxStreamsPerConnection = 3;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Connection> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Connection>> _users = new(StringComparer.Ordinal);

    // Call before reading the account from the database, so a revoke that lands in between still finds the connection.
    public bool TryRegister(string userId, HubCallerContext context)
    {
        var connectionId = context.ConnectionId;
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var owned))
            {
                owned = [];
                _users.Add(userId, owned);
            }
            else if (owned.Count >= MaxConnectionsPerUser)
            {
                return false;
            }

            var connection = new Connection(userId, context);
            owned.Add(connection);
            _connections.Add(connectionId, connection);
        }

        // Covers the paths where OnDisconnectedAsync never runs; runs inline if the connection is already gone.
        context.ConnectionAborted.Register(() => Unregister(connectionId));
        return true;
    }

    public void Unregister(string connectionId)
    {
        StreamSlot[] streams;
        lock (_gate)
        {
            if (!_connections.Remove(connectionId, out var connection))
            {
                return;
            }

            streams = [.. connection.Streams];
            var owned = _users[connection.UserId];
            owned.Remove(connection);
            if (owned.Count == 0)
            {
                _users.Remove(connection.UserId);
            }
        }

        foreach (var stream in streams)
        {
            stream.Cancel();
        }
    }

    // Null when the connection is gone, revoked, or already at its cap.
    public StreamSlot? TryAcquireStream(string connectionId, int clinicId)
    {
        lock (_gate)
        {
            if (
                !_connections.TryGetValue(
                    connectionId,
                    out var connection
                ) || connection.Revoked || connection.Streams.Count >= MaxStreamsPerConnection
            )
            {
                return null;
            }

            var slot = new StreamSlot(this, connection, clinicId);
            connection.Streams.Add(slot);
            return slot;
        }
    }

    public void CancelUnauthorizedStreams(string connectionId, ClinicHubAccess access)
    {
        StreamSlot[] unauthorized;
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var connection))
            {
                return;
            }

            unauthorized = [.. connection.Streams.Where(stream => !access.CanView(stream.ClinicId))];
        }

        foreach (var stream in unauthorized)
        {
            stream.Cancel();
        }
    }

    public void AbortUser(string userId)
    {
        Connection[] targets;
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var owned))
            {
                return;
            }

            targets = [.. owned];
            foreach (var target in targets)
            {
                target.Revoked = true;
            }
        }

        foreach (var target in targets)
        {
            target.Context.Abort();
        }
    }

    private void Release(Connection connection, StreamSlot slot)
    {
        lock (_gate)
        {
            connection.Streams.Remove(slot);
        }
    }

    internal sealed class Connection(string userId, HubCallerContext context)
    {
        public string UserId { get; } = userId;

        public HubCallerContext Context { get; } = context;

        public List<StreamSlot> Streams { get; } = [];

        public bool Revoked { get; set; }
    }

    internal sealed class StreamSlot(UserConnectionRegistry registry, Connection connection, int clinicId) : IDisposable
    {
        private readonly CancellationTokenSource _revoked = new();

        public int ClinicId { get; } = clinicId;

        public CancellationToken Revoked => _revoked.Token;

        public void Cancel()
        {
            try
            {
                _revoked.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The stream ended between the snapshot of the list and this call.
            }
        }

        public void Dispose()
        {
            registry.Release(connection, this);
            _revoked.Dispose();
        }
    }
}
