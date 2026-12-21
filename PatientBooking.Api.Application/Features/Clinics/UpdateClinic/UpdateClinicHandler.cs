using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.UpdateClinic;

public sealed class UpdateClinicHandler(
    IPatientBookingDbContext patientBookingDbContext,
    TimeProvider clock,
    IClinicCacheInvalidator cacheInvalidator
)
{
    public async Task<Outcome> HandleAsync(int id, UpdateClinicDto updateDto, CancellationToken ct)
    {
        // Load entity to track → Check if found
        Clinic? clinic = await patientBookingDbContext.Clinics.FirstOrDefaultAsync(
            c => c.Id == id && c.DeletedAtUtc == null,
            ct
        );

        if (clinic is null)
        {
            return ClinicErrors.NotFound(id);
        }

        if (await patientBookingDbContext.IsClinicNameTakenAsync(updateDto.Name, excludingId: id, ct))
        {
            return ClinicErrors.NameTaken(updateDto.Name);
        }

        clinic.UpdateDetails(updateDto.Name, updateDto.Address, clock.GetUtcNow());

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return ClinicErrors.NameTaken(updateDto.Name);
        }

        // Evict cached catalog reads (after the commit, never before)
        await cacheInvalidator.InvalidateAsync(id);

        return Success.Instance;
    }
}
