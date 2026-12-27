using System.Diagnostics;
using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.BackgroundServices;

// At least once: a crash after the broker ack resends the same event id. WorkflowOutboxDispatcher purges sent rows.
public sealed class KafkaOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    BookingEventTopicProvisioner topicProvisioner,
    OutboxWakeUp wakeUp,
    IOptions<KafkaSettings> settings,
    TimeProvider clock,
    ILogger<KafkaOutboxDispatcher> logger
) : BackgroundService
{
    private const int BatchSize = 20;
    private const int QuarantineAttempts = 20;
    private const string EventSource = "/patientbooking/bookings";
    private const string UnreadablePayloadError = "UnreadablePayload";

    private static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UnavailableDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    // Bounds how long a batch keeps its row locks and connection while the broker is away.
    private static readonly TimeSpan MessageTimeout = TimeSpan.FromSeconds(10);

    // A disposed or broken producer never completes its sends, so each one also ends on our own clock.
    private static readonly TimeSpan SendDeadline = MessageTimeout + TimeSpan.FromSeconds(3);

    // Set from librdkafka's callback thread. An idempotent producer cannot be used again after a fatal error.
    private volatile bool _hasFatalError;

    // One worker, so an outage cannot drain the connection pool and no other batch shares a request with a single send.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunHeartbeatAsync(stoppingToken), RunWorkerAsync(stoppingToken));

    // Finds rows no pulse announced: deferred rows that came due and rows left by a stopped instance.
    private async Task RunHeartbeatAsync(CancellationToken ct)
    {
        using PeriodicTimer timer = new(FallbackInterval, clock);
        do
        {
            wakeUp.NotifyKafka();
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task RunWorkerAsync(CancellationToken ct)
    {
        IProducer<string, byte[]>? producer = null;
        bool isTopicReady = false;
        try
        {
            await foreach (bool _ in wakeUp.KafkaPulses.ReadAllAsync(ct))
            {
                try
                {
                    // Every send of the previous round has ended by now, so none is left waiting on the old producer.
                    if (_hasFatalError)
                    {
                        producer?.Dispose();
                        producer = null;
                    }

                    producer ??= BuildProducer();
                    if (!isTopicReady)
                    {
                        await topicProvisioner.EnsureAsync(ct);
                        isTopicReady = true;
                    }

                    BatchResult result;
                    do
                    {
                        result = await DispatchBatchAsync(producer, ct);
                    }
                    while (result == BatchResult.MoreWaiting);

                    // A missing topic looks like any other timeout, so the next round checks it again.
                    isTopicReady = result != BatchResult.BrokerFailed;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.KafkaOutboxDispatchFailed(ex);
                }
            }
        }
        finally
        {
            producer?.Dispose();
        }
    }

    private IProducer<string, byte[]> BuildProducer()
    {
        _hasFatalError = false;
        ProducerConfig config = new()
        {
            BootstrapServers = settings.Value.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            CompressionType = CompressionType.Zstd,
            LingerMs = 5,
            BatchSize = 65536,
            MessageTimeoutMs = (int)MessageTimeout.TotalMilliseconds,
        };

        return new ProducerBuilder<string, byte[]>(config)
            .SetErrorHandler((_, error) => OnClientError(error))
            .SetLogHandler(static (_, _) =>
            { })
            .Build();
    }

    private void OnClientError(Error error)
    {
        if (error.IsFatal)
        {
            _hasFatalError = true;
        }

        logger.KafkaClientError("producer", error.Code, error.IsFatal);
    }

    private async Task<BatchResult> DispatchBatchAsync(IProducer<string, byte[]> producer, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);

        DateTimeOffset now = clock.GetUtcNow();
        List<OutboxMessage> claimed = await db
            .OutboxMessages
            .FromSql(
                $"""
                SELECT * FROM "OutboxMessages"
                WHERE "DispatchedAtUtc" IS NULL
                  AND "Transport" = 'Kafka'
                  AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {now})
                ORDER BY "CreatedAtUtc"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """
            )
            .ToListAsync(ct);

        if (claimed.Count == 0)
        {
            return BatchResult.Drained;
        }

        List<Guid> confirmed = new(claimed.Count);
        bool isBrokerAvailable = await SendClaimedAsync(producer, claimed, confirmed, ct);

        if (confirmed.Count > 0)
        {
            DateTimeOffset dispatchedAt = clock.GetUtcNow();
            await db
                .OutboxMessages
                .Where(m => confirmed.Contains(m.Id))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.DispatchedAtUtc, dispatchedAt).SetProperty(
                        m => m.DispatchAttempts,
                        m => m.DispatchAttempts + 1
                    ),
                    ct
                );
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (!isBrokerAvailable)
        {
            return BatchResult.BrokerFailed;
        }

        return claimed.Count == BatchSize ? BatchResult.MoreWaiting : BatchResult.Drained;
    }

    // False when the broker stopped answering. Failures are recorded on the tracked rows.
    private async Task<bool> SendClaimedAsync(
        IProducer<string, byte[]> producer,
        List<OutboxMessage> claimed,
        List<Guid> confirmed,
        CancellationToken ct
    )
    {
        // The broker refuses a whole request for one bad record, so rows refused before go out alone.
        ILookup<bool, OutboxMessage> byRefused = claimed.ToLookup(m => m.DispatchAttempts > 0);
        SendResult[] results = await Task.WhenAll(byRefused[false].Select(m => SendAsync(producer, m, ct)));

        bool isBrokerAvailable = true;
        foreach (SendResult result in results)
        {
            isBrokerAvailable &= ApplyResult(result, confirmed);
        }

        foreach (OutboxMessage message in byRefused[true])
        {
            // Stops at the first timeout. Otherwise each single send could wait its full timeout with the locks held.
            if (!isBrokerAvailable)
            {
                break;
            }

            isBrokerAvailable = ApplyResult(await SendAsync(producer, message, ct), confirmed);
        }

        return isBrokerAvailable;
    }

    // Never throws for a failed send, so one row cannot fail the batch.
    private async Task<SendResult> SendAsync(
        IProducer<string, byte[]> producer,
        OutboxMessage message,
        CancellationToken ct
    )
    {
        using Activity? activity = KafkaTelemetry.Source.StartActivity(
            "booking-events send",
            ActivityKind.Producer,
            message.TraceParent
        );
        using CancellationTokenSource deadline = new(SendDeadline, clock);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);

        SendResult result;
        try
        {
            if (IsReadable(message))
            {
                await producer.ProduceAsync(message.Destination, BuildMessage(message, activity), linked.Token);
                result = new SendResult(message, SendStatus.Confirmed, Error: null);
            }
            else
            {
                result = new SendResult(message, SendStatus.Refused, UnreadablePayloadError);
            }
        }
        catch (KafkaException ex)
        {
            if (ex.Error.IsFatal)
            {
                _hasFatalError = true;
            }

            // Only an error about this record counts. Everything else is the broker's or the network's state.
            bool isRefused = !ex.Error.IsFatal &&
                ex.Error.Code is (ErrorCode.MsgSizeTooLarge or ErrorCode.InvalidRecord);
            SendStatus status = isRefused ? SendStatus.Refused : SendStatus.Unavailable;
            result = new SendResult(message, status, ex.Error.Code.ToString());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = new SendResult(message, SendStatus.Unavailable, nameof(ErrorCode.Local_MsgTimedOut));
        }

        if (result.Status != SendStatus.Confirmed)
        {
            activity?.SetStatus(ActivityStatusCode.Error, result.Error);
        }

        return result;
    }

    // Consumers skip what they cannot read, so an unreadable row stays here where an operator can see it.
    private static bool IsReadable(OutboxMessage message) =>
        BookingEventReader.Read(Encoding.UTF8.GetBytes(message.Payload))?.EventId == message.Id;

    // CloudEvents Kafka binding in binary mode: metadata in headers, the stored payload unchanged as the value.
    private static Message<string, byte[]> BuildMessage(OutboxMessage message, Activity? activity)
    {
        Headers headers = new()
        {
            { "ce_specversion", "1.0"u8.ToArray() },
            { "ce_id", Encoding.UTF8.GetBytes(message.Id.ToString()) },
            { "ce_type", Encoding.UTF8.GetBytes(message.EventType) },
            { "ce_source", Encoding.UTF8.GetBytes(EventSource) },
            { "ce_time", Encoding.UTF8.GetBytes(message.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)) },
            { "content-type", "application/json"u8.ToArray() },
        };
        if ((activity?.Id ?? message.TraceParent) is { } traceParent)
        {
            headers.Add("traceparent", Encoding.UTF8.GetBytes(traceParent));
        }

        return new Message<string, byte[]>
        {
            Key = message.MessageKey,
            Value = Encoding.UTF8.GetBytes(message.Payload),
            Headers = headers,
        };
    }

    // False when the broker did not answer for this row.
    private bool ApplyResult(SendResult result, List<Guid> confirmed)
    {
        OutboxMessage message = result.Message;
        switch (result.Status)
        {
            case SendStatus.Confirmed:
                confirmed.Add(message.Id);
                return true;
            case SendStatus.Refused:
                RecordRefusal(message, result.Error ?? string.Empty);
                return true;
            default:
                // No attempt counted, so an outage never quarantines a healthy row.
                message.DeferDispatch(result.Error ?? string.Empty, clock.GetUtcNow() + UnavailableDelay);
                return false;
        }
    }

    // A row that keeps being refused is parked for good. An operator resets NextAttemptAtUtc to replay it.
    private void RecordRefusal(OutboxMessage message, string error)
    {
        bool isExhausted = message.DispatchAttempts + 1 >= QuarantineAttempts;
        TimeSpan backoff = TimeSpan.FromSeconds(
            Math.Min(Math.Pow(2, message.DispatchAttempts), MaxBackoff.TotalSeconds)
        );
        message.RecordDispatchFailure(error, isExhausted ? DateTimeOffset.MaxValue : clock.GetUtcNow() + backoff);
        if (isExhausted)
        {
            logger.KafkaOutboxRowQuarantined(message.Id, message.Destination, message.DispatchAttempts, error);
        }
    }

    private enum BatchResult
    {
        Drained,
        MoreWaiting,
        BrokerFailed,
    }

    private enum SendStatus
    {
        Confirmed,
        Refused,
        Unavailable,
    }

    private sealed record SendResult(OutboxMessage Message, SendStatus Status, string? Error);
}
