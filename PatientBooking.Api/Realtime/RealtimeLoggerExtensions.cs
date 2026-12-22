namespace PatientBooking.Api.Realtime;

// No user ids, tokens, or connection strings in any of these.
internal static partial class RealtimeLoggerExtensions
{
    [LoggerMessage(EventId = 3800, Level = LogLevel.Warning, Message = "Realtime dispatch queue is full at {Capacity} items; dropped the oldest")]
    public static partial void LogDispatchItemDropped(this ILogger logger, int capacity);

    [LoggerMessage(EventId = 3801, Level = LogLevel.Error, Message = "Realtime delivery to local connections failed")]
    public static partial void LogDeliveryFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3802, Level = LogLevel.Warning, Message = "Realtime backplane is unavailable; retrying while this instance delivers locally")]
    public static partial void LogBackplaneUnavailable(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3803, Level = LogLevel.Information, Message = "Realtime backplane subscribed")]
    public static partial void LogBackplaneSubscribed(this ILogger logger);

    [LoggerMessage(EventId = 3804, Level = LogLevel.Warning, Message = "Realtime backplane publish to {Channel} failed")]
    public static partial void LogBackplanePublishFailed(this ILogger logger, Exception exception, string channel);

    [LoggerMessage(EventId = 3805, Level = LogLevel.Warning, Message = "Ignored a malformed realtime backplane message on {Channel}")]
    public static partial void LogBackplaneMessageIgnored(this ILogger logger, string channel);

    [LoggerMessage(EventId = 3806, Level = LogLevel.Information, Message = "Closed hub connection {ConnectionId}: the user is at the connection limit")]
    public static partial void LogConnectionLimitReached(this ILogger logger, string connectionId);

    [LoggerMessage(EventId = 3807, Level = LogLevel.Information, Message = "Closed hub connection {ConnectionId}: the account is unavailable")]
    public static partial void LogConnectionRejected(this ILogger logger, string connectionId);
}
