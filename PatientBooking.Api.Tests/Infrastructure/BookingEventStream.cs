using System.Globalization;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using PatientBooking.Api.Application.Messaging;

namespace PatientBooking.Api.Tests.Infrastructure;

// One booking topic and one consumer group on the test broker.
public sealed class BookingEventStream(string bootstrapServers, string topic, string consumerGroup)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    public string Topic => topic;

    public string ConsumerGroup => consumerGroup;

    public IReadOnlyList<TopicPartition> Partitions { get; } =
        [.. Enumerable.Range(0, 3).Select(p => new TopicPartition(topic, p))];

    // Names no other test uses. The ConsumerGroup column holds 64 characters, so keep the purpose short.
    public static BookingEventStream CreateIsolated(string bootstrapServers, string purpose)
    {
        string name = $"{purpose}-{Guid.NewGuid():N}";
        return new BookingEventStream(bootstrapServers, $"{name}-topic", $"{name}-group");
    }

    public static Message<byte[], byte[]> Message(int clinicId, byte[]? payload) =>
        new() { Key = Encoding.UTF8.GetBytes(clinicId.ToString(CultureInfo.InvariantCulture)), Value = payload! };

    public static Message<byte[], byte[]> Message(BookingEvent bookingEvent) =>
        Message(bookingEvent.ClinicId, Serialize(bookingEvent));

    public static byte[] Serialize(BookingEvent bookingEvent) =>
        JsonSerializer.SerializeToUtf8Bytes(bookingEvent, BookingEventJsonContext.Default.BookingEvent);

    public static Task WaitAsync(Func<bool> condition, CancellationToken ct) =>
        WaitAsync(() => Task.FromResult(condition()), ct);

    public static async Task WaitAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Deadline);
        while (!await condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), deadline.Token);
        }
    }

    // A broker answers for a new topic before every partition leader is ready. Workers started too early reopen once.
    public Task WaitUntilReadyAsync(CancellationToken ct) =>
        WaitAsync(
            () =>
            {
                try
                {
                    return ReadWatermarks().Count == Partitions.Count;
                }
                catch (KafkaException e) when (IsLeaderStarting(e.Error.Code))
                {
                    return false;
                }
            },
            ct
        );

    public Task ProduceAsync(IEnumerable<BookingEvent> events, CancellationToken ct) =>
        ProduceAsync(events.Select(e => (Partition.Any, Message(e))), ct);

    public async Task ProduceAsync(
        IEnumerable<(Partition Partition, Message<byte[], byte[]> Message)> messages,
        CancellationToken ct
    )
    {
        ProducerConfig config = new() { BootstrapServers = bootstrapServers };
        using IProducer<byte[], byte[]> producer = new ProducerBuilder<byte[], byte[]>(config).Build();
        await Task.WhenAll(
            messages.Select(m => producer.ProduceAsync(new TopicPartition(topic, m.Partition), m.Message, ct))
        );
    }

    // The group's committed offsets reached the end of every partition that holds records.
    public bool IsCaughtUp()
    {
        Dictionary<TopicPartition, long> committed = ReadCommitted()
            .ToDictionary(o => o.TopicPartition, o => o.Offset.Value);
        return ReadWatermarks().All(p =>
            p.Offsets.High == p.Offsets.Low || committed[p.Partition] == p.Offsets.High.Value
        );
    }

    public IReadOnlyList<TopicPartitionOffset> ReadCommitted()
    {
        using IConsumer<byte[], byte[]> reader = NewReader();
        long start = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                return reader.Committed(Partitions, QueryTimeout);
            }
            catch (KafkaException e) when (
                IsCoordinatorStarting(e.Error.Code) && TimeProvider.System.GetElapsedTime(start) < Deadline
            )
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(200));
            }
        }
    }

    public IReadOnlyList<(TopicPartition Partition, WatermarkOffsets Offsets)> ReadWatermarks()
    {
        using IConsumer<byte[], byte[]> reader = NewReader();
        return [.. Partitions.Select(p => (p, reader.QueryWatermarkOffsets(p, QueryTimeout)))];
    }

    // One set of partitions per group member. Empty until the broker reports a finished rebalance.
    public async Task<IReadOnlyList<IReadOnlyList<int>>> ReadAssignmentsAsync()
    {
        using IAdminClient admin = NewAdmin();
        try
        {
            DescribeConsumerGroupsResult result = await admin.DescribeConsumerGroupsAsync([consumerGroup]);
            ConsumerGroupDescription group = result.ConsumerGroupDescriptions.Single();
            return group.State == ConsumerGroupState.Stable ? [.. group.Members.Select(PartitionsOf)] : [];
        }
        catch (DescribeConsumerGroupsException)
        {
            // The group does not exist before its first member joins.
            return [];
        }
    }

    public Task ResetToStartAsync() => SetCommittedAsync(0);

    public async Task SetCommittedAsync(long offset)
    {
        using IAdminClient admin = NewAdmin();
        await admin.AlterConsumerGroupOffsetsAsync(
            [
                new ConsumerGroupTopicPartitionOffsets(
                    consumerGroup,
                    [.. Partitions.Select(p => new TopicPartitionOffset(p, offset))]
                ),
            ]
        );
    }

    public async Task DeleteRecordsAsync()
    {
        using IAdminClient admin = NewAdmin();
        await admin.DeleteRecordsAsync(
            [.. ReadWatermarks().Select(p => new TopicPartitionOffset(p.Partition, p.Offsets.High))]
        );
    }

    public async Task DeleteGroupAsync()
    {
        using IAdminClient admin = NewAdmin();
        await admin.DeleteGroupsAsync([consumerGroup]);
    }

    public async Task DeleteTopicAsync()
    {
        using IAdminClient admin = NewAdmin();
        await admin.DeleteTopicsAsync([topic]);
    }

    // A broker that just started answers offset requests with these until its coordinator has loaded.
    private static bool IsCoordinatorStarting(ErrorCode code) =>
        code is ErrorCode.NotCoordinatorForGroup or ErrorCode.GroupCoordinatorNotAvailable
            or ErrorCode.GroupLoadInProgress;

    // The client reports Local_UnknownPartition itself while its metadata does not list the partition yet.
    private static bool IsLeaderStarting(ErrorCode code) =>
        code
            is ErrorCode.NotLeaderForPartition
                or ErrorCode.LeaderNotAvailable
                or ErrorCode.UnknownTopicOrPart
                or ErrorCode.Local_UnknownPartition;

    private static IReadOnlyList<int> PartitionsOf(MemberDescription member) =>
        [.. member.Assignment.TopicPartitions.Select(p => p.Partition.Value)];

    // Never subscribes, so it reads the group's offsets without joining it.
    private IConsumer<byte[], byte[]> NewReader() =>
        new ConsumerBuilder<byte[], byte[]>(new ConsumerConfig
        {
            BootstrapServers = bootstrapServers,
            GroupId = consumerGroup,
            EnableAutoCommit = false,
        }).Build();

    private IAdminClient NewAdmin() =>
        new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrapServers }).Build();
}
