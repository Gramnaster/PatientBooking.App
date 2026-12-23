using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using RabbitMQ.Client;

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

    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken ct)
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
                return false;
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
                message.Destination,
                mandatory: true,
                properties,
                Encoding.UTF8.GetBytes(message.Payload),
                linked.Token
            );

            isReusable = true;
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            logger.WorkflowPublishFailed(ex, message.Id, message.Destination);
            return false;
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
