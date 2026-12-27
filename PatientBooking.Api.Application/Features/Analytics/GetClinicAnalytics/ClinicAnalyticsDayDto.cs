namespace PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;

/// <summary>A clinic's booking totals for one UTC day. A change counts on the day it happened, not on the appointment's day.</summary>
/// <param name="Date">UTC day.</param>
/// <param name="CreatedCount">Bookings made that day.</param>
/// <param name="CheckedInCount">Patients checked in.</param>
/// <param name="CompletedCount">Consultations completed.</param>
/// <param name="CancelledCount">Bookings cancelled.</param>
/// <param name="NoShowCount">Bookings marked as no-show.</param>
/// <param name="AverageWaitSeconds">Average wait from check-in to consultation start; null when no consultation started.</param>
/// <param name="ConfirmedRevenue">Fees of the completed bookings.</param>
/// <param name="UpdatedAtUtc">Time of the newest change counted.</param>
public sealed record ClinicAnalyticsDayDto(
    DateOnly Date,
    int CreatedCount,
    int CheckedInCount,
    int CompletedCount,
    int CancelledCount,
    int NoShowCount,
    double? AverageWaitSeconds,
    decimal ConfirmedRevenue,
    DateTimeOffset UpdatedAtUtc
);
