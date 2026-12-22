using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

/// <summary>Hand-written read model over one clinic's bookings for one day.</summary>
public interface IClinicBoardReadStore
{
    /// <summary>Reads the day's non-deleted bookings with each waiting patient's queue position.</summary>
    /// <param name="clinicId">Clinic whose board is read.</param>
    /// <param name="boardDate">UTC appointment date.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Slots ordered by appointment start, then booking identifier.</returns>
    Task<IReadOnlyList<ClinicBoardSlotDto>> GetSlotsAsync(int clinicId, DateOnly boardDate, CancellationToken ct);
}
