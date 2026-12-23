using PatientBooking.Api.Application.Messaging;
using RabbitMQ.Client;

namespace PatientBooking.Api.Infrastructure.Messaging;

// Unlike email-delivery, retry limit and dead-lettering are queue arguments here, so no broker needs a manual policy.
// Changing any argument means replacing the queue (docs/deployment.md).
public static class WorkflowTopology
{
    public const string ExchangeName = "patientbooking.workflows";
    public const string MatchingQueueName = "waitlist-matching";
    public const string MatchingFailedQueueName = "waitlist-matching.failed";
    public const string OfferExpiryQueueName = "waitlist-offer-expiry";

    private const int MatchingDeliveryLimit = 10;

    public static async Task DeclareAsync(IChannel channel, TimeSpan offerTtl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(channel);

        await channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Direct, durable: true, cancellationToken: ct);

        await DeclareQuorumQueueAsync(channel, MatchingFailedQueueName, [], ct);
        await channel.QueueBindAsync(
            MatchingFailedQueueName,
            ExchangeName,
            MatchingFailedQueueName,
            cancellationToken: ct
        );

        Dictionary<string, object?> matching = DeadLetterTo(MatchingFailedQueueName);
        matching["x-delivery-limit"] = MatchingDeliveryLimit;
        await DeclareQuorumQueueAsync(channel, MatchingQueueName, matching, ct);
        await channel.QueueBindAsync(
            MatchingQueueName,
            ExchangeName,
            WorkflowRoutingKeys.SlotOpened,
            cancellationToken: ct
        );
        await channel.QueueBindAsync(
            MatchingQueueName,
            ExchangeName,
            WorkflowRoutingKeys.OfferExpired,
            cancellationToken: ct
        );

        // One TTL for the whole queue keeps expiry order equal to arrival order. Per-message TTL would block at the head.
        Dictionary<string, object?> expiry = DeadLetterTo(WorkflowRoutingKeys.OfferExpired);
        expiry["x-message-ttl"] = (long)offerTtl.TotalMilliseconds;
        await DeclareQuorumQueueAsync(channel, OfferExpiryQueueName, expiry, ct);
        await channel.QueueBindAsync(
            OfferExpiryQueueName,
            ExchangeName,
            WorkflowRoutingKeys.OfferMade,
            cancellationToken: ct
        );
    }

    // at-least-once dead-lettering requires reject-publish overflow.
    private static Dictionary<string, object?> DeadLetterTo(string routingKey) =>
        new(StringComparer.Ordinal)
        {
            ["x-dead-letter-exchange"] = ExchangeName,
            ["x-dead-letter-routing-key"] = routingKey,
            ["x-dead-letter-strategy"] = "at-least-once",
            ["x-overflow"] = "reject-publish",
        };

    private static Task<QueueDeclareOk> DeclareQuorumQueueAsync(
        IChannel channel,
        string name,
        Dictionary<string, object?> arguments,
        CancellationToken ct
    )
    {
        arguments["x-queue-type"] = "quorum";
        return channel.QueueDeclareAsync(
            name,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: arguments,
            cancellationToken: ct
        );
    }
}
