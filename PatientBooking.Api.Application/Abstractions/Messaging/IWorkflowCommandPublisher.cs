using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Messaging;

public interface IWorkflowCommandPublisher
{
    // Confirmed only once the broker has confirmed the message reached a queue.
    Task<WorkflowPublishResult> PublishAsync(OutboxMessage message, CancellationToken ct);
}
