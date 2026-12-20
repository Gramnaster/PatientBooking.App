using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Handlers;

internal static partial class GlobalExceptionHandlerLoggerExtensions
{
    [LoggerMessage(EventId = 3200, Level = LogLevel.Error, Message = "Unhandled exception on {RequestPath}.")]
    public static partial void UnhandledException(this ILogger logger, Exception exception, string requestPath);

    // No exception object: Postgres error text can echo key values.
    [LoggerMessage(EventId = 3202, Level = LogLevel.Warning, Message = "Database concurrency conflict ({ExceptionType}) on {RequestPath}.")]
    public static partial void DatabaseConcurrencyConflict(
        this ILogger logger,
        string exceptionType,
        string requestPath
    );
}
