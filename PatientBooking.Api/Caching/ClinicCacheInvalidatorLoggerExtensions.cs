namespace PatientBooking.Api.Caching;

internal static partial class ClinicCacheInvalidatorLoggerExtensions
{
    [LoggerMessage(EventId = 3400, Level = LogLevel.Warning, Message = "Evicting the clinic catalog from {Cache} failed for clinic {ClinicId}; reads stay stale until the entry expires.")]
    public static partial void ClinicEvictionFailed(
        this ILogger logger,
        Exception exception,
        string cache,
        int clinicId
    );
}
