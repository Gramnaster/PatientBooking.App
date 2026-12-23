using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using PatientBooking.Api.Application.Features.Waitlist.ExpireWaitlistOffer;
using PatientBooking.Api.Application.Features.Waitlist.MatchOpenSlot;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace PatientBooking.Api.BackgroundServices;

// Consumes freed slots and due offers. The slice handler commits before the ack, and its inbox row drops redeliveries.
public sealed class WaitlistMatchingWorker(
    RabbitMqConnectionProvider connectionProvider,
    IServiceScopeFactory scopeFactory,
    NpgsqlDataSource dataSource,
    IOptions<WorkflowMessagingOptions> messagingOptions,
    IOptions<WaitlistOptions> waitlistOptions,
    TimeProvider clock,
    ILogger<WaitlistMatchingWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FailureDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilChannelLostAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.WaitlistWorkerLoopFailed(ex);
            }

            await Task.Delay(RetryDelay, clock, stoppingToken);
        }
    }

    private async Task ConsumeUntilChannelLostAsync(CancellationToken ct)
    {
        int maxPoolSize = new NpgsqlConnectionStringBuilder(dataSource.ConnectionString).MaxPoolSize;
        ushort concurrency =
            (ushort)WorkflowMessagingOptions.CapWorkers(messagingOptions.Value.ConsumerConcurrency, maxPoolSize);

        IChannel? channel = await connectionProvider.TryOpenChannelAsync(ct, consumerDispatchConcurrency: concurrency);
        if (channel is null)
        {
            return;
        }

        // Declared before the channel, so it outlives every callback the channel can still raise.
        using DeliveryGate gate = new();
        await using (channel.ConfigureAwait(false))
        {
            await WorkflowTopology.DeclareAsync(channel, waitlistOptions.Value.OfferTtl, ct);
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: concurrency,
                global: false,
                cancellationToken: ct
            );

            await ConsumeAsync(channel, gate, ct);
        }
    }

    // Returns only after the consumer is cancelled and the running handlers have finished.
    private async Task ConsumeAsync(IChannel channel, DeliveryGate gate, CancellationToken ct)
    {
        using CancellationTokenSource idleSignal = new();
        await using CancellationTokenRegistration registration = ct.Register(idleSignal.Cancel);

        AsyncEventingBasicConsumer consumer = new(channel);
        consumer.ReceivedAsync += async (_, ea) => await HandleDeliveryAsync(channel, gate, idleSignal, ea, ct);
        channel.ChannelShutdownAsync += async (_, _) => await TryCancelAsync(idleSignal);
        consumer.UnregisteredAsync += async (_, ea) =>
        {
            // Our own cancel, on shutdown or after a failed settlement, is not worth a warning.
            if (!ct.IsCancellationRequested && !idleSignal.IsCancellationRequested)
            {
                logger.WaitlistConsumerCancelled(string.Join(',', ea.ConsumerTags));
            }

            await TryCancelAsync(idleSignal);
        };

        // Deliveries can be dispatched even when the consume call fails, so the drain always runs.
        try
        {
            string consumerTag = await channel.BasicConsumeAsync(
                WorkflowTopology.MatchingQueueName,
                autoAck: false,
                consumer,
                cancellationToken: ct
            );

            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, clock, idleSignal.Token);
            }
            catch (OperationCanceledException)
            {
                // Shutdown, a lost channel, or a failed settlement. The outer loop reopens unless shutting down.
            }

            await StopConsumingAsync(channel, gate, consumerTag);
        }
        finally
        {
            await gate.DrainAsync();
        }
    }

    private async Task StopConsumingAsync(IChannel channel, DeliveryGate gate, string consumerTag)
    {
        if (!channel.IsOpen)
        {
            return;
        }

        try
        {
            // Shares the settlement lock, because handlers may still be settling on this channel.
            await SettleAsync(gate, async token => await channel.BasicCancelAsync(consumerTag, noWait: false, token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or OperationInterruptedException or IOException or TimeoutException)
        {
            // Closing the channel cancels the consumer anyway.
            logger.WaitlistWorkerLoopFailed(ex);
        }
    }

    private static async Task TryCancelAsync(CancellationTokenSource idleSignal)
    {
        try
        {
            await idleSignal.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // The consume call already ended.
        }
    }

    private async Task HandleDeliveryAsync(
        IChannel channel,
        DeliveryGate gate,
        CancellationTokenSource idleSignal,
        BasicDeliverEventArgs ea,
        CancellationToken ct
    )
    {
        // Left unsettled once the channel is draining, so the broker delivers it again.
        if (ct.IsCancellationRequested || !gate.TryEnter())
        {
            return;
        }

        try
        {
            // Parsed before the first await, because the client owns the body buffer.
            string? messageId = ea.BasicProperties.MessageId;
            string routingKey = ea.RoutingKey;
            ulong deliveryTag = ea.DeliveryTag;
            using Activity? activity = StartActivity(ea);
            Func<IServiceProvider, Task>? work = ReadWork(ea, messageId, ct);

            if (work is null)
            {
                // Retrying cannot fix the payload, so it goes straight to the failed queue.
                activity?.SetStatus(ActivityStatusCode.Error);
                await SettleAsync(
                    gate,
                    token => channel.BasicNackAsync(deliveryTag, multiple: false, requeue: false, token)
                );
                return;
            }

            if (await TryRunAsync(work, messageId, routingKey, ct))
            {
                // Not tied to shutdown: the work has committed, so the ack should still go out.
                await SettleAsync(gate, token => channel.BasicAckAsync(deliveryTag, multiple: false, token));
                return;
            }

            activity?.SetStatus(ActivityStatusCode.Error);

            // Reject, not nack: only a rejected delivery counts toward the queue's delivery limit.
            await Task.Delay(FailureDelay, clock, ct);
            await SettleAsync(gate, token => channel.BasicRejectAsync(deliveryTag, requeue: true, token));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Closing the channel returns the unsettled delivery, and the inbox drops it if it had committed.
            logger.WaitlistSettleFailed(ex);
            await TryCancelAsync(idleSignal);
        }
        finally
        {
            gate.Exit();
        }
    }

    private async Task SettleAsync(DeliveryGate gate, Func<CancellationToken, ValueTask> settle)
    {
        using CancellationTokenSource timeout = new(SettleTimeout, clock);
        try
        {
            await gate.SettleAsync(settle, timeout.Token);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            // A timeout is a failure even during shutdown, so it must not look like a cancellation.
            throw new TimeoutException("The channel operation timed out.", ex);
        }
    }

    private async Task<bool> TryRunAsync(
        Func<IServiceProvider, Task> work,
        string? messageId,
        string routingKey,
        CancellationToken ct
    )
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            await work(scope.ServiceProvider);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.WaitlistMessageFailed(ex, messageId, routingKey);
            return false;
        }
    }

    // Null when the message is malformed. An expired offer keeps its original type header, so only the routing key tells.
    private Func<IServiceProvider, Task>? ReadWork(BasicDeliverEventArgs ea, string? messageId, CancellationToken ct)
    {
        JsonException? error = null;
        try
        {
            if (Guid.TryParse(messageId, out Guid id) && id != Guid.Empty)
            {
                switch (ea.RoutingKey)
                {
                    case WorkflowRoutingKeys.SlotOpened when JsonSerializer.Deserialize(
                        ea.Body.Span,
                        WorkflowJsonContext.Default.SlotOpened
                    ) is { } slot && IsValid(slot):
                        return services => services.GetRequiredService<MatchOpenSlotHandler>().HandleAsync(
                            id,
                            slot,
                            ct
                        );
                    case WorkflowRoutingKeys.OfferExpired when JsonSerializer.Deserialize(
                        ea.Body.Span,
                        WorkflowJsonContext.Default.OfferExpiry
                    ) is { } expiry && IsValid(expiry):
                        return services => services.GetRequiredService<ExpireWaitlistOfferHandler>().HandleAsync(
                            id,
                            expiry,
                            ct
                        );
                    default:
                        break;
                }
            }
        }
        catch (JsonException ex)
        {
            error = ex;
        }

        logger.WaitlistMessageMalformed(messageId, ea.RoutingKey, error);
        return null;
    }

    // Npgsql only writes UTC, so another offset would fail on every retry.
    private static bool IsValid(SlotOpened slot) =>
        slot.ClinicId > 0 && slot.SlotStartUtc !=
            default && slot.SlotStartUtc.Offset == TimeSpan.Zero && slot.SlotEndUtc.Offset == TimeSpan.Zero && slot.SlotEndUtc > slot.SlotStartUtc;

    private static bool IsValid(OfferExpiry expiry) =>
        expiry.WaitlistEntryId > 0 && expiry.OfferExpiresAtUtc !=
            default && expiry.OfferExpiresAtUtc.Offset == TimeSpan.Zero;

    private static Activity? StartActivity(BasicDeliverEventArgs ea)
    {
        string? traceParent = ea.BasicProperties.Headers?.TryGetValue("traceparent", out object? value) == true &&
            value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
        ActivityContext.TryParse(traceParent, traceState: null, isRemote: true, out ActivityContext parent);
        return WorkflowTelemetry.Source.StartActivity($"waitlist {ea.RoutingKey}", ActivityKind.Consumer, parent);
    }

    // Serializes settlements on the shared channel and lets the consumer wait for its running handlers.
    internal sealed class DeliveryGate : IDisposable
    {
        // Only entered handlers and the consumer touch this, so it is safe to dispose after the drain.
        private readonly SemaphoreSlim _settling = new(1, 1);
        private readonly Lock _sync = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _running;
        private bool _isDraining;

        // Nothing disposable is touched here, so a late callback is safe.
        public bool TryEnter()
        {
            lock (_sync)
            {
                if (_isDraining)
                {
                    return false;
                }

                _running++;
                return true;
            }
        }

        public void Exit()
        {
            lock (_sync)
            {
                if (--_running == 0 && _isDraining)
                {
                    _drained.TrySetResult();
                }
            }
        }

        // No handler starts once this is called.
        public Task DrainAsync()
        {
            lock (_sync)
            {
                _isDraining = true;
                if (_running == 0)
                {
                    _drained.TrySetResult();
                }
            }

            return _drained.Task;
        }

        public async Task SettleAsync(Func<CancellationToken, ValueTask> settle, CancellationToken ct)
        {
            await _settling.WaitAsync(ct);
            try
            {
                await settle(ct);
            }
            finally
            {
                _settling.Release();
            }
        }

        public void Dispose() => _settling.Dispose();
    }
}
