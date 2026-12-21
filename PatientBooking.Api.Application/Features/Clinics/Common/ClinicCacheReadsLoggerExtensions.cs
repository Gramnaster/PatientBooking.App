using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

internal static partial class ClinicCacheReadsLoggerExtensions
{
    [LoggerMessage(EventId = 3401, Level = LogLevel.Warning, Message = "Removing a not-found clinic read from the cache failed ({ExceptionType}); the request still answers not found.")]
    public static partial void ClinicNotFoundEvictionFailed(this ILogger logger, string exceptionType);
}
