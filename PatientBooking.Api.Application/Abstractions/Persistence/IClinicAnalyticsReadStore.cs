using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

/// <summary>Hand-written read model over a clinic's daily metrics.</summary>
public interface IClinicAnalyticsReadStore
{
    /// <summary>Reads the metrics rows of a range of days in one database round trip.</summary>
    /// <param name="clinicId">Clinic to read.</param>
    /// <param name="firstDay">First UTC day.</param>
    /// <param name="lastDay">Last UTC day, included.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>One row per day that has data, oldest first.</returns>
    Task<IReadOnlyList<ClinicDailyMetrics>> GetDaysAsync(
        int clinicId,
        DateOnly firstDay,
        DateOnly lastDay,
        CancellationToken ct
    );
}
