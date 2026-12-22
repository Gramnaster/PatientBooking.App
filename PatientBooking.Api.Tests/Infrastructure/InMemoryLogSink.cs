using System.Collections.Concurrent;
using System.Globalization;
using Serilog.Core;
using Serilog.Events;

namespace PatientBooking.Api.Tests.Infrastructure;

public sealed class InMemoryLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> events = new();

    // Each event as one string: message, property values, and exception.
    public IReadOnlyList<string> Lines =>
        [
            .. events.Select(
                item =>
                    $"{item.RenderMessage(CultureInfo.InvariantCulture)} {string.Join(' ', item.Properties.Select(p => $"{p.Key}={p.Value}"))} {item.Exception}"
            ),
        ];

    public void Emit(LogEvent logEvent) => events.Enqueue(logEvent);
}
