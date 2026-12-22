namespace PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;

/// <summary>A clinic's board for one UTC day.</summary>
/// <param name="ClinicId">Clinic the board belongs to.</param>
/// <param name="Date">UTC date of the board.</param>
/// <param name="OpenTime">Opening time for that weekday in UTC; null when the clinic is closed or has no hours.</param>
/// <param name="CloseTime">Closing time for that weekday in UTC; null when the clinic is closed or has no hours.</param>
/// <param name="Slots">The day's bookings ordered by appointment start. Cancelled bookings are left out.</param>
public sealed record ClinicBoardDto(
    int ClinicId,
    DateOnly Date,
    TimeOnly? OpenTime,
    TimeOnly? CloseTime,
    IReadOnlyList<ClinicBoardSlotDto> Slots
);
