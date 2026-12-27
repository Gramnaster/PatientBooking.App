using Confluent.Kafka;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;

namespace PatientBooking.Api.BackgroundServices;

// Keeps no table. Every assignment rebuilds the windows from recent records, and committed ones raise no alert again.
public sealed class ClinicSlaMonitorWorker(
    BookingEventTopicProvisioner topicProvisioner,
    IClinicOperationsNotifier notifier,
    IOptions<KafkaSettings> kafka,
    IOptions<ClinicSlaSettings> sla,
    TimeProvider clock,
    ILogger<ClinicSlaMonitorWorker> logger
) : BackgroundService
{
    public const string ConsumerGroup = "sla-monitor";

    private static readonly TimeSpan IdleWait = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan ReopenDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OffsetQueryTimeout = TimeSpan.FromSeconds(10);

    // The consumer calls back on the thread that reads, so none of these needs a lock.
    private readonly Dictionary<int, ClinicWaitWindow> windows = [];
    private readonly Dictionary<TopicPartition, long> firstNewOffsets = [];
    private readonly Dictionary<TopicPartition, long> uncommitted = [];

    // Only isolated tests change it.
    internal string GroupId { get; init; } = ConsumerGroup;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await topicProvisioner.EnsureAsync(stoppingToken);
                Watch(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.SlaMonitorFailed(ex);
                await Task.Delay(ReopenDelay, clock, stoppingToken);
            }
        }
    }

    // Consume blocks its thread. The host runs ExecuteAsync on the thread pool, so startup never waits for it.
    private void Watch(CancellationToken ct)
    {
        // Left over from a consumer that failed. Another member may already be past them.
        uncommitted.Clear();
        using IConsumer<byte[], byte[]> consumer = BuildConsumer();
        try
        {
            consumer.Subscribe(topicProvisioner.Topic);
            while (!ct.IsCancellationRequested)
            {
                ConsumeResult<byte[], byte[]>? record = uncommitted.Count == 0
                    ? consumer.Consume(ct)
                    : consumer.Consume(IdleWait);
                bool alerted = record is not null && Handle(record);

                // At once after an alert, so a crash has little time to repeat it. Otherwise when the topic is quiet.
                if (alerted || record is null)
                {
                    Commit(consumer);
                }
            }
        }
        finally
        {
            CloseQuietly(consumer);
        }
    }

    // Returns true when it raised an alert.
    private bool Handle(ConsumeResult<byte[], byte[]> record)
    {
        bool isNew = record.Offset.Value >= firstNewOffsets[record.TopicPartition];
        if (isNew)
        {
            uncommitted[record.TopicPartition] = record.Offset.Value + 1;
        }

        // The projector already logs invalid records.
        BookingEvent? started = BookingEventReader.Read(record.Message.Value);
        if (started is not { EventType: BookingEventTypes.ConsultationStarted, WaitTimeSeconds: { } waitSeconds })
        {
            return false;
        }

        // Too old to matter, or too far ahead to be a clock difference.
        DateTimeOffset now = clock.GetUtcNow();
        DateTimeOffset startedAt = started.OccurredAtUtc;
        DropIdleWindows(now);
        if (startedAt <= now - (2 * sla.Value.Window) || startedAt > now + sla.Value.Window)
        {
            return false;
        }

        if (!windows.TryGetValue(started.ClinicId, out ClinicWaitWindow? window))
        {
            window = new ClinicWaitWindow(started.ClinicId, sla.Value.Window, sla.Value.MaxAverageWait);
            windows.Add(started.ClinicId, window);
        }

        // Committed events only restore the alert history. New ones alert only while they are live.
        bool mayAlert = !isNew || startedAt > now - sla.Value.Window;
        ClinicSlaAlertNotification? alert = window.Add(started.EventId, startedAt, waitSeconds, now, mayAlert);
        if (alert is null || !isNew)
        {
            return false;
        }

        notifier.PublishClinicSlaAlert(alert);
        logger.ClinicSlaAlertRaised(alert.ClinicId, alert.AverageWaitSeconds, alert.WaitSampleCount);
        return true;
    }

    // Such a window holds no live sample and its last alert no longer suppresses anything.
    private void DropIdleWindows(DateTimeOffset now)
    {
        DateTimeOffset oldest = now - (2 * sla.Value.Window);
        int[] idle = [.. windows.Where(w => w.Value.EndUtc <= oldest).Select(w => w.Key)];
        foreach (int clinicId in idle)
        {
            windows.Remove(clinicId);
        }
    }

    private void Commit(IConsumer<byte[], byte[]> consumer)
    {
        if (uncommitted.Count > 0)
        {
            consumer.Commit(uncommitted.Select(o => new TopicPartitionOffset(o.Key, o.Value)));
            uncommitted.Clear();
        }
    }

    // Two windows of records: one for the samples and one before it for the last alert.
    private IEnumerable<TopicPartitionOffset> StartFromRecentRecords(
        IConsumer<byte[], byte[]> consumer,
        List<TopicPartition> partitions
    )
    {
        windows.Clear();
        firstNewOffsets.Clear();
        uncommitted.Clear();
        if (partitions.Count == 0)
        {
            return [];
        }

        // Read before the time lookup, so a record that arrives in between is not missed.
        Dictionary<TopicPartition, long> ends = partitions.ToDictionary(
            p => p,
            p => consumer.QueryWatermarkOffsets(p, OffsetQueryTimeout).High.Value
        );
        foreach (TopicPartitionOffset committed in consumer.Committed(partitions, OffsetQueryTimeout))
        {
            // Past the end means the topic was created again, so all of it is new.
            bool isKnown = !committed.Offset.IsSpecial && committed.Offset.Value <= ends[committed.TopicPartition];
            firstNewOffsets[committed.TopicPartition] = isKnown ? committed.Offset.Value : 0;
        }

        Timestamp since = new(clock.GetUtcNow() - (2 * sla.Value.Window));
        return [
            .. consumer.OffsetsForTimes(
                partitions.Select(p => new TopicPartitionTimestamp(p, since)),
                OffsetQueryTimeout
            ).Select(o => o.Offset.IsSpecial ? new TopicPartitionOffset(o.TopicPartition, ends[o.TopicPartition]) : o),
        ];
    }

    private IConsumer<byte[], byte[]> BuildConsumer()
    {
        ConsumerConfig config = new()
        {
            BootstrapServers = kafka.Value.BootstrapServers,
            GroupId = GroupId,
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
        };

        // Bytes for key and value, so no deserializer can throw on a bad message.
        return new ConsumerBuilder<byte[], byte[]>(config)
            .SetErrorHandler((_, error) => logger.KafkaClientError("SLA consumer", error.Code, error.IsFatal))
            .SetLogHandler(static (_, _) =>
            { })
            .SetPartitionsAssignedHandler(StartFromRecentRecords)
            .SetPartitionsRevokedHandler((_, _) => uncommitted.Clear())
            .Build();
    }

    private void CloseQuietly(IConsumer<byte[], byte[]> consumer)
    {
        try
        {
            consumer.Close();
        }
        catch (KafkaException ex)
        {
            logger.KafkaClientError("SLA consumer", ex.Error.Code, ex.Error.IsFatal);
        }
    }
}
