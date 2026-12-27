namespace PatientBooking.Api.Domain;

// Read model rebuilt from booking events. Only the analytics projector writes it, with set-based SQL.
public class ClinicDailyMetrics
{
    public int ClinicId { get; init; }
    public DateOnly DateUtc { get; init; }
    public int CreatedCount { get; init; }
    public int CheckedInCount { get; init; }
    public int CompletedCount { get; init; }
    public int CancelledCount { get; init; }
    public int NoShowCount { get; init; }
    public long TotalWaitSeconds { get; init; }
    public int WaitSampleCount { get; init; }
    public decimal ConfirmedRevenue { get; init; }

    // The latest event time applied, not the wall clock, so a replay gives an identical row.
    public DateTimeOffset UpdatedAtUtc { get; init; }
}
