using System.Globalization;
using System.Text.Json;
using Confluent.Kafka;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Reads what really reached Kafka for one clinic, which is the message key.
internal static class BookingEventLog
{
    public const string Created = "booking.created.v1";
    public const string CheckedIn = "booking.checked-in.v1";
    public const string Completed = "booking.completed.v1";
    public const string Cancelled = "booking.cancelled.v1";

    private const string Topic = "patientbooking.booking-events";

    private static readonly TimeSpan BrokerTimeout = TimeSpan.FromSeconds(10);

    public static async Task<IReadOnlyList<PublishedEvent>> ReadAsync(ConformanceFixture fixture, int clinicId)
    {
        string key = clinicId.ToString(CultureInfo.InvariantCulture);

        // The dispatcher marks a row only after the broker acknowledged it, so the log is complete from then on.
        await Eventually.TrueAsync(
            async () => await fixture.Database.CountAsync(
                """
                SELECT count(*) FROM "OutboxMessages"
                WHERE "Transport" = 'Kafka' AND "MessageKey" = $1 AND "DispatchedAtUtc" IS NULL
                """,
                key
            ) == 0,
            "every booking event of the clinic is dispatched"
        );

        using IAdminClient admin =
            new AdminClientBuilder(new AdminClientConfig { BootstrapServers = fixture.KafkaBootstrapServers }).Build();
        ConsumerConfig config = new()
        {
            BootstrapServers = fixture.KafkaBootstrapServers,
            GroupId = $"conformance-{Guid.NewGuid():N}",
            EnableAutoCommit = false,
        };
        using IConsumer<string, byte[]> consumer = new ConsumerBuilder<string, byte[]>(config).Build();

        // Delivery is at least once (ADR 015), so a repeated event id is one event.
        Dictionary<Guid, PublishedEvent> byEventId = [];
        TopicMetadata topic = admin.GetMetadata(Topic, BrokerTimeout).Topics.Single();
        foreach (PartitionMetadata partition in topic.Partitions)
        {
            TopicPartition target = new(Topic, partition.PartitionId);
            ReadPartition(consumer, target, key, byEventId);
        }

        PublishedEvent[] events = [.. byEventId.Values];
        PublishedEvent[] repeated = [.. events.GroupBy(e => e).Where(g => g.Count() > 1).Select(g => g.Key)];
        Assert.True(
            repeated.Length == 0,
            $"Published under two event ids: {string.Join(", ", repeated.Select(e => e.ToString()))}"
        );
        return events;
    }

    private static void ReadPartition(
        IConsumer<string, byte[]> consumer,
        TopicPartition target,
        string key,
        Dictionary<Guid, PublishedEvent> byEventId
    )
    {
        WatermarkOffsets offsets = consumer.QueryWatermarkOffsets(target, BrokerTimeout);
        if (offsets.High.Value <= offsets.Low.Value)
        {
            return;
        }

        consumer.Assign(new TopicPartitionOffset(target, offsets.Low));
        long read;
        do
        {
            ConsumeResult<string, byte[]>? result = consumer.Consume(BrokerTimeout);
            Assert.True(result is not null, $"Kafka stopped answering while reading {target}.");
            read = result.Offset.Value;
            if (string.Equals(result.Message.Key, key, StringComparison.Ordinal))
            {
                using JsonDocument payload = JsonDocument.Parse(result.Message.Value);
                byEventId.TryAdd(
                    payload.RootElement.GetProperty("eventId").GetGuid(),
                    new PublishedEvent(
                        payload.RootElement.GetProperty("bookingId").GetInt32(),
                        payload.RootElement.GetProperty("eventType").GetString()!
                    )
                );
            }
        }
        while (read < offsets.High.Value - 1);
    }
}
