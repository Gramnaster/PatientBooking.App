namespace PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;

/// <summary>A clinic's booking totals over a range of UTC days.</summary>
/// <param name="ClinicId">Clinic the totals belong to.</param>
/// <param name="From">First UTC day of the range.</param>
/// <param name="To">Last UTC day of the range, included.</param>
/// <param name="CreatedCount">Bookings made in the range.</param>
/// <param name="CheckedInCount">Patients checked in.</param>
/// <param name="CompletedCount">Consultations completed.</param>
/// <param name="CancelledCount">Bookings cancelled.</param>
/// <param name="NoShowCount">Bookings marked as no-show.</param>
/// <param name="AverageWaitSeconds">Average wait from check-in to consultation start; null when no consultation started.</param>
/// <param name="ConfirmedRevenue">Fees of the completed bookings.</param>
/// <param name="Days">One entry per UTC day that has data, oldest first.</param>
public sealed record ClinicAnalyticsDto(
    int ClinicId,
    DateOnly From,
    DateOnly To,
    int CreatedCount,
    int CheckedInCount,
    int CompletedCount,
    int CancelledCount,
    int NoShowCount,
    double? AverageWaitSeconds,
    decimal ConfirmedRevenue,
    IReadOnlyList<ClinicAnalyticsDayDto> Days
);
