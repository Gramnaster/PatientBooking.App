using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Domain;

// Outbox for workflow commands and domain events. Email keeps its own EmailOutboxMessage pipeline.
public class OutboxMessage
{
    public Guid Id { get; init; }
    public OutboxTransport Transport { get; init; }

    // RabbitMQ routing key or Kafka topic.
    public string Destination { get; init; } = string.Empty;
    public string MessageKey { get; init; } = string.Empty;
    public string EventType { get; init; } = string.Empty;
    public int SchemaVersion { get; init; } = 1;

    // Never holds personal data: identifiers and times only.
    public string Payload { get; init; } = string.Empty;

    // W3C traceparent of the request that staged the message.
    public string? TraceParent { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    // The dispatcher sets this in SQL for a whole batch at once, after the broker confirms.
    public DateTimeOffset? DispatchedAtUtc { get; init; }
    public int DispatchAttempts { get; private set; }

    // Null means due now.
    public DateTimeOffset? NextAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }

    // For a message staged now that must not go out before a given time.
    public void DelayUntil(DateTimeOffset dueAtUtc) => NextAttemptAtUtc = dueAtUtc;

    // For an unreachable broker: no attempt is counted, so an outage never quarantines a healthy row.
    public void DeferDispatch(string error, DateTimeOffset nextAttemptAtUtc)
    {
        LastError = error;
        NextAttemptAtUtc = nextAttemptAtUtc;
    }

    public void RecordDispatchFailure(string error, DateTimeOffset nextAttemptAtUtc)
    {
        DispatchAttempts++;
        LastError = error;
        NextAttemptAtUtc = nextAttemptAtUtc;
    }
}
