using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;

public sealed class UpdateOperatingHoursHandler(
    IPatientBookingDbContext patientBookingDbContext,
    IClinicCacheInvalidator cacheInvalidator
)
{
    public async Task<Outcome> HandleAsync(
        int clinicId,
        IReadOnlyList<UpdateClinicOperatingHoursDto> days,
        CancellationToken ct
    )
    {
        Clinic? clinic = await patientBookingDbContext
            .Clinics
            .Include(c => c.OperatingHours)
            .FirstOrDefaultAsync(c => c.Id == clinicId && c.DeletedAtUtc == null, ct);

        if (clinic is null)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        // A PUT replaces the whole week; the clinic rejects gaps, duplicates, and invalid windows.
        Outcome replaced = clinic.ReplaceOperatingHours([
            .. days.Select(d => new OperatingWindow(d.DayOfWeek, d.OpenTime, d.CloseTime))
        ]);
        if (replaced.Value is AppError error)
        {
            return error;
        }

        await patientBookingDbContext.SaveChangesAsync(ct);

        // Evict cached catalog reads (after the commit, never before)
        await cacheInvalidator.InvalidateAsync(clinicId);

        return Success.Instance;
    }
}
