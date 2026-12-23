using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Messaging;

// Builds the outbox rows for the waitlist workflow. Callers add them in the transaction that makes them true.
public static class WorkflowMessages
{
    public static OutboxMessage SlotOpened(SlotOpened slot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);

        return Create(
            WorkflowRoutingKeys.SlotOpened,
            slot.ClinicId,
            JsonSerializer.Serialize(slot, WorkflowJsonContext.Default.SlotOpened),
            now
        );
    }

    public static OutboxMessage OfferMade(OfferExpiry expiry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(expiry);

        return Create(WorkflowRoutingKeys.OfferMade, expiry.WaitlistEntryId, Serialize(expiry), now);
    }

    // Skips the delay queue. For an expiry that arrived early, so it waits in the outbox until it is due.
    public static OutboxMessage OfferExpired(OfferExpiry expiry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(expiry);

        OutboxMessage message = Create(
            WorkflowRoutingKeys.OfferExpired,
            expiry.WaitlistEntryId,
            Serialize(expiry),
            now
        );
        message.DelayUntil(expiry.OfferExpiresAtUtc);
        return message;
    }

    private static string Serialize(OfferExpiry expiry) =>
        JsonSerializer.Serialize(expiry, WorkflowJsonContext.Default.OfferExpiry);

    private static OutboxMessage Create(string routingKey, int key, string payload, DateTimeOffset now) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Transport = OutboxTransport.RabbitMq,
            Destination = routingKey,
            MessageKey = key.ToString(CultureInfo.InvariantCulture),
            EventType = routingKey,
            Payload = payload,
            TraceParent = Activity.Current?.Id,
            CreatedAtUtc = now,
        };
}
