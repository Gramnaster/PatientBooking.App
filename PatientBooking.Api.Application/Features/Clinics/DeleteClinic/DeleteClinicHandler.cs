using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.DeleteClinic;

public sealed class DeleteClinicHandler(
    IPatientBookingDbContext patientBookingDbContext,
    TimeProvider clock,
    IClinicCacheInvalidator cacheInvalidator
)
{
    public async Task<Outcome> HandleAsync(int id, CancellationToken ct)
    {
        Clinic? clinic = await patientBookingDbContext.Clinics.FirstOrDefaultAsync(
            c => c.Id == id && c.DeletedAtUtc == null,
            ct
        );

        if (clinic is null)
        {
            return ClinicErrors.NotFound(id);
        }

        clinic.SoftDelete(clock.GetUtcNow());
        await patientBookingDbContext.SaveChangesAsync(ct);

        // Evict cached catalog reads (after the commit, never before)
        await cacheInvalidator.InvalidateAsync(id);

        return Success.Instance;
    }
}
