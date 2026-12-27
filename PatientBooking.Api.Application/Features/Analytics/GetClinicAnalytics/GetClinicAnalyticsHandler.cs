using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;

// The cached hours lookup also answers 404 for a missing or deleted clinic. Metrics are always read live.
public sealed class GetClinicAnalyticsHandler(
    GetOperatingHoursHandler operatingHours,
    IClinicAnalyticsReadStore readStore
)
{
    public async Task<Outcome<ClinicAnalyticsDto>> HandleAsync(
        int clinicId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct
    )
    {
        Outcome<IReadOnlyList<GetClinicOperatingHoursDto>> hours = await operatingHours.HandleAsync(clinicId, ct);

        return hours switch
        {
            Success<IReadOnlyList<GetClinicOperatingHoursDto>> =>
                new Success<ClinicAnalyticsDto>(
                    Summarize(clinicId, from, to, await readStore.GetDaysAsync(clinicId, from, to, ct))
                ),
            AppError error => error,
        };
    }

    private static ClinicAnalyticsDto Summarize(
        int clinicId,
        DateOnly from,
        DateOnly to,
        IReadOnlyList<ClinicDailyMetrics> days
    ) =>
        new(
            clinicId,
            from,
            to,
            days.Sum(d => d.CreatedCount),
            days.Sum(d => d.CheckedInCount),
            days.Sum(d => d.CompletedCount),
            days.Sum(d => d.CancelledCount),
            days.Sum(d => d.NoShowCount),
            // Weighted by consultations, which an average of the daily averages would not be.
            AverageWait(days.Sum(d => d.TotalWaitSeconds), days.Sum(d => d.WaitSampleCount)),
            days.Sum(d => d.ConfirmedRevenue),
            [
                .. days.Select(
                    d => new ClinicAnalyticsDayDto(
                        d.DateUtc,
                        d.CreatedCount,
                        d.CheckedInCount,
                        d.CompletedCount,
                        d.CancelledCount,
                        d.NoShowCount,
                        AverageWait(d.TotalWaitSeconds, d.WaitSampleCount),
                        d.ConfirmedRevenue,
                        d.UpdatedAtUtc
                    )
                ),
            ]
        );

    private static double? AverageWait(long totalSeconds, int samples) =>
        samples == 0 ? null : (double)totalSeconds / samples;
}
