using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

[Collection(KafkaCollection.Name)]
public sealed class KafkaRoundTripTests(KafkaTestFixture fixture)
{
    private static readonly TimeSpan BrokerTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ProduceAsync_KeyedMessageWithTraceparent_IsConsumedIntact()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string topic = $"round-trip-{Guid.NewGuid():N}";
        byte[] value = Encoding.UTF8.GetBytes("""{"clinicId":42}""");
        byte[] traceparent = Encoding.ASCII.GetBytes("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");
        await CreateTopicAsync(topic, ct);

        using IProducer<string, byte[]> producer = new ProducerBuilder<string, byte[]>(
            new ProducerConfig
            {
                BootstrapServers = fixture.BootstrapServers,
                Acks = Acks.All,
                EnableIdempotence = true,
                CompressionType = CompressionType.Zstd,
                MessageTimeoutMs = (int)BrokerTimeout.TotalMilliseconds,
            }
        ).Build();
        await producer.ProduceAsync(
            topic,
            new Message<string, byte[]>
            {
                Key = "42",
                Value = value,
                Headers = new Headers { { "traceparent", traceparent } },
            },
            ct
        );

        using IConsumer<string, byte[]> consumer = new ConsumerBuilder<string, byte[]>(
            new ConsumerConfig
            {
                BootstrapServers = fixture.BootstrapServers,
                GroupId = topic,
                EnableAutoCommit = false,
                AutoOffsetReset = AutoOffsetReset.Earliest,
            }
        ).Build();
        consumer.Subscribe(topic);
        using CancellationTokenSource consumeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        consumeTimeout.CancelAfter(BrokerTimeout);
        ConsumeResult<string, byte[]> consumed = consumer.Consume(consumeTimeout.Token);
        consumer.Close();

        Assert.Equal("42", consumed.Message.Key);
        Assert.Equal(value, consumed.Message.Value);
        Assert.Equal(traceparent, consumed.Message.Headers.GetLastBytes("traceparent"));
    }

    private async Task CreateTopicAsync(string topic, CancellationToken ct)
    {
        using IAdminClient admin = new AdminClientBuilder(
            new AdminClientConfig { BootstrapServers = fixture.BootstrapServers }
        ).Build();

        // The admin API takes no token, so WaitAsync adds cancellation on top of the request timeouts.
        await admin
            .CreateTopicsAsync(
                [new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }],
                new CreateTopicsOptions { RequestTimeout = BrokerTimeout, OperationTimeout = BrokerTimeout }
            )
            .WaitAsync(ct);
    }
}
