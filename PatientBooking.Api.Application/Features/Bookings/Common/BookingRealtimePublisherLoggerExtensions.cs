using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

internal static partial class BookingRealtimePublisherLoggerExtensions
{
    [LoggerMessage(EventId = 3700, Level = LogLevel.Warning, Message = "Queue positions were not published for clinic {ClinicId} on {Date}.")]
    public static partial void QueuePositionPublishFailed(
        this ILogger logger,
        Exception exception,
        int clinicId,
        DateOnly date
    );
}
