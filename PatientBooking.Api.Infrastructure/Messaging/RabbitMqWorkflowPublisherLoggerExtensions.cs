using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Infrastructure.Messaging;

internal static partial class RabbitMqWorkflowPublisherLoggerExtensions
{
    [LoggerMessage(EventId = 3900, Level = LogLevel.Warning, Message = "Workflow message {MessageId} not published - no channel available.")]
    public static partial void WorkflowPublishSkipped(this ILogger logger, Guid messageId);

    [LoggerMessage(EventId = 3901, Level = LogLevel.Warning, Message = "Workflow message {MessageId} to {Destination} was not confirmed by the broker.")]
    public static partial void WorkflowPublishFailed(
        this ILogger logger,
        Exception exception,
        Guid messageId,
        string destination
    );
}
