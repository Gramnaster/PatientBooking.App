namespace PatientBooking.Api.Domain;

// Marks a message as handled by one consumer. Its primary key makes a redelivery a no-op.
public class InboxMessageConsumer
{
    public Guid MessageId { get; init; }
    public string ConsumerName { get; init; } = string.Empty;
    public DateTimeOffset ProcessedAtUtc { get; init; }
}
