using System.Buffers;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;

namespace PatientBooking.Api.Tests.Infrastructure;

// Keeps the bytes a client received, so checks see fields that the typed DTOs would drop.
public sealed class RecordingHubProtocol(IHubProtocol inner) : IHubProtocol
{
    private readonly ConcurrentQueue<(HubMessage Message, byte[] Bytes)> received = new();

    public string Name => inner.Name;

    public int Version => inner.Version;

    public TransferFormat TransferFormat => inner.TransferFormat;

    public IReadOnlyList<byte[]> Frames => [.. received.Select(frame => frame.Bytes)];

    // The wire bytes of the first event or stream item whose payload matches.
    public byte[] FrameOf<T>(Func<T, bool> match) =>
        received.First(frame =>
        {
            object? payload = frame.Message switch
            {
                InvocationMessage invocation => invocation.Arguments[0],
                StreamItemMessage item => item.Item,
                _ => null,
            };
            return payload is T typed && match(typed);
        }).Bytes;

    public bool TryParseMessage(ref ReadOnlySequence<byte> input, IInvocationBinder binder, out HubMessage message)
    {
        ReadOnlySequence<byte> before = input;
        if (!inner.TryParseMessage(ref input, binder, out HubMessage? parsed))
        {
            message = null!;
            return false;
        }

        message = parsed;
        received.Enqueue((parsed, before.Slice(0, input.Start).ToArray()));
        return true;
    }

    public void WriteMessage(HubMessage message, IBufferWriter<byte> output) => inner.WriteMessage(message, output);

    public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message) => inner.GetMessageBytes(message);

    public bool IsVersionSupported(int version) => inner.IsVersionSupported(version);
}
