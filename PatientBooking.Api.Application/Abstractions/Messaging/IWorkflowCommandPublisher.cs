using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Messaging;

public interface IWorkflowCommandPublisher
{
    // True only once the broker has confirmed the message reached a queue.
    Task<bool> PublishAsync(OutboxMessage message, CancellationToken ct);
}
