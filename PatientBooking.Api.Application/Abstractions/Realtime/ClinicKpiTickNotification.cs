namespace PatientBooking.Api.Application.Abstractions.Realtime;

// The day's running totals, never deltas, so a lost or reordered tick does no harm.
public sealed record ClinicKpiTickNotification(
    int ClinicId,
    DateOnly DateUtc,
    int CreatedCount,
    int CheckedInCount,
    int CompletedCount,
    int CancelledCount,
    int NoShowCount,
    long TotalWaitSeconds,
    int WaitSampleCount,
    decimal ConfirmedRevenue,
    DateTimeOffset UpdatedAtUtc
);
