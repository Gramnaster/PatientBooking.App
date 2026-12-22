using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;

// The cached hours lookup also answers 404 for a missing or deleted clinic. Bookings are always read live.
public sealed class GetClinicBoardHandler(GetOperatingHoursHandler operatingHours, IClinicBoardReadStore readStore)
{
    public async Task<Outcome<ClinicBoardDto>> HandleAsync(int clinicId, DateOnly date, CancellationToken ct)
    {
        Outcome<IReadOnlyList<GetClinicOperatingHoursDto>> hours = await operatingHours.HandleAsync(clinicId, ct);

        return hours switch
        {
            Success<IReadOnlyList<GetClinicOperatingHoursDto>> week =>
                new Success<ClinicBoardDto>(await BuildBoardAsync(clinicId, date, week.Value, ct)),
            AppError error => error,
        };
    }

    private async Task<ClinicBoardDto> BuildBoardAsync(
        int clinicId,
        DateOnly date,
        IReadOnlyList<GetClinicOperatingHoursDto> week,
        CancellationToken ct
    )
    {
        GetClinicOperatingHoursDto? day = week.FirstOrDefault(h => h.DayOfWeek == date.DayOfWeek);
        IReadOnlyList<ClinicBoardSlotDto> slots = await readStore.GetSlotsAsync(clinicId, date, ct);

        return new ClinicBoardDto(clinicId, date, day?.OpenTime, day?.CloseTime, slots);
    }
}
