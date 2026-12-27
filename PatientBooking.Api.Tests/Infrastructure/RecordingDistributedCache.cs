using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Caching.Distributed;

namespace PatientBooking.Api.Tests.Infrastructure;

// A working in-process L2 that reports each write in order, so a test can see what HybridCache stores in the background.
internal sealed class RecordingDistributedCache : IDistributedCache
{
    private readonly ConcurrentDictionary<string, byte[]> entries = new(StringComparer.Ordinal);
    private readonly Channel<string> writes = Channel.CreateUnbounded<string>();

    // The payload of the oldest write not read yet, as text.
    public ValueTask<string> ReadNextWriteAsync(CancellationToken ct) => writes.Reader.ReadAsync(ct);

    public byte[]? Get(string key) => entries.GetValueOrDefault(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        entries[key] = value;
        writes.Writer.TryWrite(Encoding.UTF8.GetString(value));
    }

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        Set(key, value, options);
        return Task.CompletedTask;
    }

    public void Refresh(string key)
    {
    }

    public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

    public void Remove(string key) => entries.TryRemove(key, out _);

    public Task RemoveAsync(string key, CancellationToken token = default)
    {
        Remove(key);
        return Task.CompletedTask;
    }
}
