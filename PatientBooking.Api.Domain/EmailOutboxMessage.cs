namespace PatientBooking.Api.Domain;

// Shared outbox for every background-delivered email (booking confirmation, registration
// confirmation, and any future kind) - deliberately carries no domain-specific foreign key. A
// feature composes its own Subject/HtmlBody before staging one of these in its own transaction.
public class EmailOutboxMessage
{
    public Guid Id { get; init; }

    // Denormalized from the envelope inside Payload - lets an operator find "was this email queued"
    // by recipient without parsing JSON. Not a foreign key: every email kind populates it the same
    // way, so it stays a shared, not domain-specific, field.
    public string Recipient { get; init; } = string.Empty;

    // Diagnostic only - never switched on by the dispatcher or consumer. Lets an operator (or a
    // test) tell which of several rows for the same recipient is which, without parsing Payload.
    public string? Kind { get; init; }

    public string Payload { get; init; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? DispatchedAtUtc { get; private set; }

    // Set only when the envelope's ExpiresAtUtc passed before the dispatcher could publish it -
    // distinct from DispatchedAtUtc so an expired row stops being polled without ever being
    // recorded as sent. MarkDispatched and MarkExpired each leave the other unset.
    public DateTimeOffset? ExpiredAtUtc { get; private set; }

    public int DispatchAttempts { get; private set; }
    public string? LastError { get; private set; }

    public void MarkDispatched(DateTimeOffset now)
    {
        DispatchAttempts++;
        DispatchedAtUtc = now;
        LastError = null;
    }

    // Counts the attempt and keeps the row pending, so the next poll retries it.
    public void RecordDispatchFailure(string error)
    {
        DispatchAttempts++;
        LastError = error;
    }

    // Not an attempt: the row stops being polled without ever being recorded as sent.
    public void MarkExpired(DateTimeOffset now)
    {
        ExpiredAtUtc = now;
        LastError = "Expired before dispatch.";
    }
}
