using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace PatientBooking.Api.Realtime;

// Keeps HTTP writes from waiting on sockets: a full queue drops its oldest item.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by dependency injection.")]
internal sealed class RealtimeDispatchQueue
{
    private const int Capacity = 1024;

    private readonly Channel<RealtimeDispatchItem> _channel;

    public RealtimeDispatchQueue(ILogger<RealtimeDispatchQueue> logger) =>
        _channel = Channel.CreateBounded<RealtimeDispatchItem>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => logger.LogDispatchItemDropped(Capacity)
        );

    public ChannelReader<RealtimeDispatchItem> Reader => _channel.Reader;

    public void Enqueue(RealtimeDispatchItem item) => _channel.Writer.TryWrite(item);
}
