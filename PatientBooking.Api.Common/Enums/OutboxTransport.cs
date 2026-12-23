namespace PatientBooking.Api.Common.Enums;

/// <summary>Names the broker an outbox message is published to.</summary>
public enum OutboxTransport
{
    /// <summary>Workflow commands.</summary>
    RabbitMq = 0,
    /// <summary>Domain events.</summary>
    Kafka = 1,
}
