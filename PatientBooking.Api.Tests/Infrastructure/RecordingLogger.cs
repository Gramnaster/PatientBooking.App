using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Tests.Infrastructure;

// Keeps every entry with its rendered text, exception included.
public sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(EventId Id, string Text)> entries = new();

    public IReadOnlyCollection<(EventId Id, string Text)> Entries => entries;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        ArgumentNullException.ThrowIfNull(formatter);
        entries.Enqueue((eventId, $"{formatter(state, exception)} {exception}"));
    }
}
