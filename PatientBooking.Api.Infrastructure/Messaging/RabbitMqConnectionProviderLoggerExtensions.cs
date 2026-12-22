using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Infrastructure.Messaging;

internal static partial class RabbitMqConnectionProviderLoggerExtensions
{
    [LoggerMessage(EventId = 3200, Level = LogLevel.Warning, Message = "RabbitMQ broker unreachable at {HostName}:{Port} ({Reason}). Continuing without it.")]
    public static partial void RabbitMqConnectFailed(
        this ILogger logger,
        Exception? exception,
        string hostName,
        int port,
        string reason
    );

    [LoggerMessage(EventId = 3201, Level = LogLevel.Warning, Message = "Failed to open a RabbitMQ channel.")]
    public static partial void RabbitMqChannelFailed(this ILogger logger, Exception exception);
}
