using System.Diagnostics.Tracing;

namespace PatientBooking.Api.Tests.Infrastructure;

// Counts callers that joined a HybridCache read already in progress. The event covers the whole process, and tests run one at a time.
public sealed class StampedeJoinListener : EventListener
{
    private int joined;

    public int Joined => Volatile.Read(ref joined);

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        ArgumentNullException.ThrowIfNull(eventSource);
        if (eventSource.Name == "Microsoft-Extensions-HybridCache")
        {
            EnableEvents(eventSource, EventLevel.Verbose);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (eventData.EventName == "StampedeJoin")
        {
            Interlocked.Increment(ref joined);
        }
    }
}
