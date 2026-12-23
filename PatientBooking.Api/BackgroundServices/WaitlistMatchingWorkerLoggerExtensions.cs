namespace PatientBooking.Api.BackgroundServices;

internal static partial class WaitlistMatchingWorkerLoggerExtensions
{
    [LoggerMessage(EventId = 3904, Level = LogLevel.Warning, Message = "Waitlist worker loop failed - reconnecting shortly.")]
    public static partial void WaitlistWorkerLoopFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3905, Level = LogLevel.Warning, Message = "Waitlist consumer cancelled by the broker: {ConsumerTags}")]
    public static partial void WaitlistConsumerCancelled(this ILogger logger, string consumerTags);

    [LoggerMessage(EventId = 3906, Level = LogLevel.Error, Message = "Malformed waitlist message {MessageId} ({RoutingKey}) dead-lettered.")]
    public static partial void WaitlistMessageMalformed(
        this ILogger logger,
        string? messageId,
        string routingKey,
        Exception? exception
    );

    [LoggerMessage(EventId = 3907, Level = LogLevel.Warning, Message = "Waitlist message {MessageId} ({RoutingKey}) failed - returning it for another attempt.")]
    public static partial void WaitlistMessageFailed(
        this ILogger logger,
        Exception exception,
        string? messageId,
        string routingKey
    );

    [LoggerMessage(EventId = 3908, Level = LogLevel.Warning, Message = "Could not settle a waitlist delivery - the broker will redeliver it.")]
    public static partial void WaitlistSettleFailed(this ILogger logger, Exception exception);
}
