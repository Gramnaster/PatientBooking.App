using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.BackgroundServices;

// Offsets are committed after the database, so a crash in between redelivers the batch and the stored claims drop it.
public sealed class ClinicAnalyticsProjectorWorker(
    ClinicMetricsProjectionStore store,
    BookingEventTopicProvisioner topicProvisioner,
    IClinicOperationsNotifier notifier,
    IOptions<KafkaSettings> settings,
    TimeProvider clock,
    ILogger<ClinicAnalyticsProjectorWorker> logger
) : BackgroundService
{
    // Never rename: the claims are stored under this name, so a new one would count every event again.
    public const string ConsumerGroup = "analytics-projector";

    private const int MaxBatchSize = 500;

    // The usual OpenTelemetry limit. Exporters drop links past it.
    private const int MaxTraceLinks = 128;

    private static readonly TimeSpan DrainWait = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan MaxDrainTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReopenDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OffsetQueryTimeout = TimeSpan.FromSeconds(10);

    // Only isolated tests and replay rehearsals change it.
    internal string GroupId { get; init; } = ConsumerGroup;

    // Any failure closes the consumer and reopens it at the committed offsets, so no message is lost.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await topicProvisioner.EnsureAsync(stoppingToken);
                await ConsumeAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.AnalyticsProjectorFailed(ex);
                await Task.Delay(ReopenDelay, clock, stoppingToken);
            }
        }
    }

    // Consume blocks its thread. The host runs ExecuteAsync on the thread pool, so startup never waits for it.
    private async Task ConsumeAsync(CancellationToken ct)
    {
        using IConsumer<byte[], byte[]> consumer = BuildConsumer();
        try
        {
            consumer.Subscribe(topicProvisioner.Topic);
            while (!ct.IsCancellationRequested)
            {
                await ProjectAsync(consumer, DrainBatch(consumer, ct), ct);
            }
        }
        finally
        {
            CloseQuietly(consumer);
        }
    }

    // Leaves the group at once. Auto-commit is off, so this stores no offsets.
    private void CloseQuietly(IConsumer<byte[], byte[]> consumer)
    {
        try
        {
            consumer.Close();
        }
        catch (KafkaException ex)
        {
            logger.KafkaClientError("consumer", ex.Error.Code, ex.Error.IsFatal);
        }
    }

    private IConsumer<byte[], byte[]> BuildConsumer()
    {
        ConsumerConfig config = new()
        {
            BootstrapServers = settings.Value.BootstrapServers,
            GroupId = GroupId,
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
        };

        // Bytes for key and value, so no deserializer can throw on a bad message.
        return new ConsumerBuilder<byte[], byte[]>(config)
            .SetErrorHandler((_, error) => logger.KafkaClientError("consumer", error.Code, error.IsFatal))
            .SetLogHandler(static (_, _) =>
            { })
            .SetPartitionsAssignedHandler(ReportLostRecords)
            .Build();
    }

    // Kafka silently moves to the earliest record when retention already deleted the next one to read.
    private void ReportLostRecords(IConsumer<byte[], byte[]> consumer, List<TopicPartition> partitions)
    {
        foreach (TopicPartitionOffset committed in consumer.Committed(partitions, OffsetQueryTimeout))
        {
            // Without a committed offset the projector still needs everything from offset 0.
            long next = committed.Offset.IsSpecial ? 0 : committed.Offset.Value;
            long earliest = consumer.QueryWatermarkOffsets(committed.TopicPartition, OffsetQueryTimeout).Low.Value;
            if (next < earliest)
            {
                logger.KafkaRecordsLost(committed.Topic, committed.Partition.Value, next, earliest);
            }
        }
    }

    // Waits for the first message, then takes what is already there.
    private List<ConsumeResult<byte[], byte[]>> DrainBatch(IConsumer<byte[], byte[]> consumer, CancellationToken ct)
    {
        List<ConsumeResult<byte[], byte[]>> batch = [consumer.Consume(ct)];
        long start = clock.GetTimestamp();
        while (
            batch.Count < MaxBatchSize && clock.GetElapsedTime(start) < MaxDrainTime &&
            consumer.Consume(DrainWait) is { } next
        )
        {
            batch.Add(next);
        }

        return batch;
    }

    private async Task ProjectAsync(
        IConsumer<byte[], byte[]> consumer,
        List<ConsumeResult<byte[], byte[]>> batch,
        CancellationToken ct
    )
    {
        using Activity? activity = KafkaTelemetry.Source.StartActivity(
            ActivityKind.Consumer,
            links: ReadTraceLinks(batch),
            name: "booking-events process"
        );
        activity?.SetTag("messaging.batch.message_count", batch.Count);

        List<BookingEvent> events = new(batch.Count);
        foreach (ConsumeResult<byte[], byte[]> message in batch)
        {
            if (BookingEventReader.Read(message.Message.Value) is { } bookingEvent)
            {
                events.Add(bookingEvent);
            }
            else
            {
                logger.KafkaMessageSkipped(message.Topic, message.Partition.Value, message.Offset.Value);
            }
        }

        IReadOnlyList<ClinicDailyMetrics> updated = await store.ApplyAsync(GroupId, events, ct);

        // Before the offset commit, because a redelivered batch changes no row. Today only, so a replay stays quiet.
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        foreach (ClinicDailyMetrics metrics in updated.Where(m => m.DateUtc == today))
        {
            notifier.PublishClinicKpiTick(ToNotification(metrics));
        }

        CommitOffsets(consumer, batch);
    }

    // A partition lost while draining is left out, because its new owner may already be further along.
    private static void CommitOffsets(IConsumer<byte[], byte[]> consumer, List<ConsumeResult<byte[], byte[]>> batch)
    {
        HashSet<TopicPartition> assigned = [.. consumer.Assignment];
        List<TopicPartitionOffset> next =
        [
            .. batch
                .Where(m => assigned.Contains(m.TopicPartition))
                .GroupBy(m => m.TopicPartition)
                .Select(g => new TopicPartitionOffset(g.Key, g.Max(m => m.Offset.Value) + 1)),
        ];
        if (next.Count > 0)
        {
            consumer.Commit(next);
        }
    }

    private static List<ActivityLink> ReadTraceLinks(List<ConsumeResult<byte[], byte[]>> batch)
    {
        List<ActivityLink> links = [];
        foreach (ConsumeResult<byte[], byte[]> message in batch)
        {
            if (links.Count == MaxTraceLinks)
            {
                break;
            }

            if (
                message.Message.Headers.TryGetLastBytes("traceparent", out byte[]? value) &&
                value is not null && ActivityContext.TryParse(
                    Encoding.UTF8.GetString(value),
                    traceState: null,
                    isRemote: true,
                    out ActivityContext context
                )
            )
            {
                links.Add(new ActivityLink(context));
            }
        }

        return links;
    }

    private static ClinicKpiTickNotification ToNotification(ClinicDailyMetrics metrics) =>
        new(
            metrics.ClinicId,
            metrics.DateUtc,
            metrics.CreatedCount,
            metrics.CheckedInCount,
            metrics.CompletedCount,
            metrics.CancelledCount,
            metrics.NoShowCount,
            metrics.TotalWaitSeconds,
            metrics.WaitSampleCount,
            metrics.ConfirmedRevenue,
            metrics.UpdatedAtUtc
        );
}
