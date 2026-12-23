namespace PatientBooking.Api.BackgroundServices;

internal static partial class WorkflowOutboxDispatcherLoggerExtensions
{
    [LoggerMessage(EventId = 3902, Level = LogLevel.Warning, Message = "Workflow outbox dispatch failed - retrying shortly.")]
    public static partial void WorkflowOutboxDispatchFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3903, Level = LogLevel.Warning, Message = "Workflow outbox purge failed - retrying at the next interval.")]
    public static partial void WorkflowOutboxPurgeFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3904, Level = LogLevel.Error, Message = "Workflow outbox row {MessageId} for {Destination} quarantined after {Attempts} attempts.")]
    public static partial void WorkflowOutboxRowQuarantined(
        this ILogger logger,
        Guid messageId,
        string destination,
        int attempts
    );
}
