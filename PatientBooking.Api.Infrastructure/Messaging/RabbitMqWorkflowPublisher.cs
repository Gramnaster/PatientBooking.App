using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace PatientBooking.Api.Infrastructure.Messaging;

// Reuses confirm channels, so a publish costs one broker round trip. The pool never outgrows the number of
// concurrent publishers, because a channel is opened only when none is free.
public sealed class RabbitMqWorkflowPublisher(
    RabbitMqConnectionProvider connectionProvider,
    IOptions<WaitlistOptions> waitlistOptions,
    TimeProvider clock,
    ILogger<RabbitMqWorkflowPublisher> logger
) : IWorkflowCommandPublisher, IAsyncDisposable
{
    // The caller holds row locks while it waits, so a silent broker must not hold them for long.
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentBag<IChannel> _idleChannels = [];

    public async Task<WorkflowPublishResult> PublishAsync(OutboxMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);

        using Activity? activity = WorkflowTelemetry.Source.StartActivity(
            "workflow.dispatch",
            ActivityKind.Internal,
            message.TraceParent
        );
        using CancellationTokenSource timeout = new(PublishTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        IChannel? channel = null;
        bool isReusable = false;
        try
        {
            channel = await RentChannelAsync(linked.Token);
            if (channel is null)
            {
                logger.WorkflowPublishSkipped(message.Id);
                return WorkflowPublishResult.BrokerUnavailable;
            }

            BasicProperties properties = new()
            {
                Persistent = true,
                MessageId = message.Id.ToString(),
                Type = message.EventType,
                ContentType = "application/json",
                Headers = BuildHeaders(message),
            };

            // Tracked confirms: this returns after the broker's ack and throws on a nack or an unroutable message.
            await channel.BasicPublishAsync(
                WorkflowTopology.ExchangeName,
                ResolveRoutingKey(message),
                mandatory: true,
                properties,
                Encoding.UTF8.GetBytes(message.Payload),
                linked.Token
            );

            isReusable = true;
            return WorkflowPublishResult.Confirmed;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.WorkflowPublishFailed(ex, message.Id, message.Destination);

            // A nack or a return leaves the channel open; anything else says nothing about the message.
            if (ex is not PublishException publishFailure || channel is not { IsOpen: true })
            {
                return WorkflowPublishResult.BrokerUnavailable;
            }

            return publishFailure.IsReturn ? WorkflowPublishResult.Rejected : WorkflowPublishResult.Nacked;
        }
        finally
        {
            // After any failure the channel state is unknown, so only a clean one goes back.
            if (channel is { IsOpen: true } && isReusable)
            {
                _idleChannels.Add(channel);
            }
            else if (channel is not null)
            {
                await channel.DisposeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        while (_idleChannels.TryTake(out IChannel? channel))
        {
            await channel.DisposeAsync();
        }
    }

    // An offer that lapsed while unpublished skips the delay queue, which would give it a fresh window.
    private string ResolveRoutingKey(OutboxMessage message)
    {
        if (!string.Equals(message.Destination, WorkflowRoutingKeys.OfferMade, StringComparison.Ordinal))
        {
            return message.Destination;
        }

        try
        {
            OfferExpiry? expiry = JsonSerializer.Deserialize(message.Payload, WorkflowJsonContext.Default.OfferExpiry);
            return expiry is not null && expiry.OfferExpiresAtUtc <= clock.GetUtcNow()
                ? WorkflowRoutingKeys.OfferExpired
                : message.Destination;
        }
        catch (JsonException)
        {
            // The consumer dead-letters a malformed payload.
            return message.Destination;
        }
    }

    // The client replaces traceparent with its own publish span when tracing is on. This covers the case where it is off.
    private static Dictionary<string, object?> BuildHeaders(OutboxMessage message)
    {
        Dictionary<string, object?> headers = new(StringComparer.Ordinal)
        {
            ["schema-version"] = message.SchemaVersion,
        };

        if ((Activity.Current?.Id ?? message.TraceParent) is { } traceParent)
        {
            headers["traceparent"] = traceParent;
        }

        return headers;
    }

    private async Task<IChannel?> RentChannelAsync(CancellationToken ct)
    {
        while (_idleChannels.TryTake(out IChannel? idle))
        {
            if (idle.IsOpen)
            {
                return idle;
            }

            await idle.DisposeAsync();
        }

        IChannel? channel = await connectionProvider.TryOpenChannelAsync(ct, publisherConfirms: true);
        if (channel is null)
        {
            return null;
        }

        // A lost connection closes every pooled channel, so declaring per new channel also covers a rebuilt broker.
        try
        {
            await WorkflowTopology.DeclareAsync(channel, waitlistOptions.Value.OfferTtl, ct);
            return channel;
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }
}
