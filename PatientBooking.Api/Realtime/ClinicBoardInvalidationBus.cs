using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace PatientBooking.Api.Realtime;

// Tells the board streams of one clinic and day that their snapshot is stale.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class ClinicBoardInvalidationBus
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(int ClinicId, DateOnly Date), List<Channel<bool>>> _boards = [];

    public Subscription Subscribe(int clinicId, DateOnly date)
    {
        // One slot: any number of changes before the reader wakes up means one more snapshot.
        var channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
        lock (_gate)
        {
            if (!_boards.TryGetValue((clinicId, date), out var subscribers))
            {
                subscribers = [];
                _boards.Add((clinicId, date), subscribers);
            }

            subscribers.Add(channel);
        }

        return new Subscription(this, (clinicId, date), channel);
    }

    public void Signal(int clinicId, DateOnly date)
    {
        lock (_gate)
        {
            if (_boards.TryGetValue((clinicId, date), out var subscribers))
            {
                foreach (var subscriber in subscribers)
                {
                    subscriber.Writer.TryWrite(true);
                }
            }
        }
    }

    // Removal and Subscribe share the lock, so a joining stream never lands in a list that is being dropped.
    private void Unsubscribe((int ClinicId, DateOnly Date) board, Channel<bool> channel)
    {
        lock (_gate)
        {
            if (
                _boards.TryGetValue(board, out var subscribers) && subscribers.Remove(channel) && subscribers.Count == 0
            )
            {
                _boards.Remove(board);
            }
        }
    }

    internal sealed class Subscription(
        ClinicBoardInvalidationBus bus,
        (int ClinicId, DateOnly Date) board,
        Channel<bool> channel
    ) : IDisposable
    {
        public ChannelReader<bool> Signals => channel.Reader;

        public void Dispose() => bus.Unsubscribe(board, channel);
    }
}
