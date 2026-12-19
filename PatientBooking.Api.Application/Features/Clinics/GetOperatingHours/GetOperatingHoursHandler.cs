using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

public sealed class GetOperatingHoursHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<IReadOnlyList<GetClinicOperatingHoursDto>>> HandleAsync(
        int clinicId,
        CancellationToken ct
    )
    {
        bool clinicExists = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == clinicId && c.DeletedAtUtc == null,
            ct
        );

        if (!clinicExists)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        List<GetClinicOperatingHoursDto> hours = await patientBookingDbContext
            .ClinicOperatingHours
            .AsNoTracking()
            .Where(h => h.ClinicId == clinicId)
            .Select(h => new GetClinicOperatingHoursDto(h.DayOfWeek, h.OpenTime, h.CloseTime))
            .ToListAsync(ct);

        // Sort by the enum's value instead of string for proper sorting
        hours.Sort((a, b) => a.DayOfWeek.CompareTo(b.DayOfWeek));

        return new Success<IReadOnlyList<GetClinicOperatingHoursDto>>(hours);
    }
}
