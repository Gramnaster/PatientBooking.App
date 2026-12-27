using Confluent.Kafka;

namespace PatientBooking.Api.BackgroundServices;

// Error codes and record positions only, never a payload.
internal static partial class KafkaLoggerExtensions
{
    [LoggerMessage(EventId = 4000, Level = LogLevel.Warning, Message = "Kafka {Client} reported {ErrorCode} (fatal: {IsFatal}).")]
    public static partial void KafkaClientError(this ILogger logger, string client, ErrorCode errorCode, bool isFatal);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Warning, Message = "Kafka outbox dispatch failed - retrying shortly.")]
    public static partial void KafkaOutboxDispatchFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Error, Message = "Kafka outbox row {MessageId} for {Topic} quarantined after {Attempts} attempts: {Error}.")]
    public static partial void KafkaOutboxRowQuarantined(
        this ILogger logger,
        Guid messageId,
        string topic,
        int attempts,
        string error
    );

    [LoggerMessage(EventId = 4003, Level = LogLevel.Warning, Message = "Analytics projector failed - reopening the consumer shortly.")]
    public static partial void AnalyticsProjectorFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Error, Message = "Invalid booking event skipped at {Topic} [{Partition}] @{Offset}.")]
    public static partial void KafkaMessageSkipped(this ILogger logger, string topic, int partition, long offset);

    [LoggerMessage(EventId = 4005, Level = LogLevel.Error, Message = "Kafka no longer holds the next record at {Topic} [{Partition}]: expected offset {NextOffset}, earliest {EarliestOffset}. Clinic metrics may be incomplete.")]
    public static partial void KafkaRecordsLost(
        this ILogger logger,
        string topic,
        int partition,
        long nextOffset,
        long earliestOffset
    );

    [LoggerMessage(EventId = 4006, Level = LogLevel.Warning, Message = "SLA monitor failed - reopening the consumer shortly.")]
    public static partial void SlaMonitorFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Information, Message = "Clinic {ClinicId} averages {AverageWaitSeconds} seconds of waiting over {WaitSampleCount} consultations, above its limit.")]
    public static partial void ClinicSlaAlertRaised(
        this ILogger logger,
        int clinicId,
        double averageWaitSeconds,
        int waitSampleCount
    );
}
