namespace PatientBooking.Api.Application.Abstractions.Persistence;

/// <summary>Hand-written read model over clinics, read in one database round trip.</summary>
public interface IClinicReadStore
{
    /// <summary>Reads a clinic, its operating hours, and its upcoming booking count together.</summary>
    /// <param name="clinicId">Clinic to read.</param>
    /// <param name="nowUtc">Instant that separates upcoming from past bookings; must carry offset 0.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The clinic details, or null when the clinic does not exist or is soft-deleted.</returns>
    Task<ClinicDetailsReadModel?> GetClinicDetailsAsync(int clinicId, DateTimeOffset nowUtc, CancellationToken ct);
}
