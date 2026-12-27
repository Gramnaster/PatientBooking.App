namespace PatientBooking.Api.Domain;

// Marks an event as applied by one consumer group. Purging it while Kafka still holds the event risks a double count.
public class ProcessedKafkaEvent
{
    public string ConsumerGroup { get; init; } = string.Empty;
    public Guid EventId { get; init; }
    public DateTimeOffset ProcessedAtUtc { get; init; }
}
