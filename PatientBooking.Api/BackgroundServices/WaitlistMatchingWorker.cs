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

        await using (channel.ConfigureAwait(false))
        {
            await WorkflowTopology.DeclareAsync(channel, waitlistOptions.Value.OfferTtl, ct);
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: concurrency,
                global: false,
                cancellationToken: ct
            );

            using CancellationTokenSource idleSignal = new();
            await using CancellationTokenRegistration registration = ct.Register(idleSignal.Cancel);

            AsyncEventingBasicConsumer consumer = new(channel);
            consumer.ReceivedAsync += async (_, ea) => await HandleDeliveryAsync(channel, ea, ct);
            channel.ChannelShutdownAsync += async (_, _) => await TryCancelAsync(idleSignal);
            consumer.UnregisteredAsync += async (_, ea) =>
            {
                logger.WaitlistConsumerCancelled(string.Join(',', ea.ConsumerTags));
                await TryCancelAsync(idleSignal);
            };

            await channel.BasicConsumeAsync(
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
                // Shutdown or a lost channel. The outer loop decides which.
            }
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

    private async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        // The delivery is parsed up front because the client owns its body buffer.
        string? messageId = ea.BasicProperties.MessageId;
        string routingKey = ea.RoutingKey;
        using Activity? activity = StartActivity(ea);
        Func<IServiceProvider, Task>? work = ReadWork(ea, messageId, ct);

        try
        {
            if (work is null)
            {
                // Retrying cannot fix the payload, so it goes straight to the failed queue.
                activity?.SetStatus(ActivityStatusCode.Error);
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, ct);
                return;
            }

            if (await TryRunAsync(work, messageId, routingKey, ct))
            {
                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, ct);
                return;
            }

            activity?.SetStatus(ActivityStatusCode.Error);

            // Reject, not nack: only a rejected delivery counts toward the queue's delivery limit.
            await Task.Delay(FailureDelay, clock, ct);
            await channel.BasicRejectAsync(ea.DeliveryTag, requeue: true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The unsettled delivery comes back when the channel closes, and the inbox drops it if it had committed.
            logger.WaitlistSettleFailed(ex);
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
}
