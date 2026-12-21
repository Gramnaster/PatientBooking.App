using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.CreateClinic;

public sealed class CreateClinicHandler(
    IPatientBookingDbContext patientBookingDbContext,
    TimeProvider clock,
    IClinicCacheInvalidator cacheInvalidator
)
{
    public async Task<Outcome<GetClinicDto>> HandleAsync(CreateClinicDto createDto, CancellationToken ct)
    {
        // 1. Check if it exists already.
        if (await patientBookingDbContext.IsClinicNameTakenAsync(createDto.Name, excludingId: null, ct))
        {
            return ClinicErrors.NameTaken(createDto.Name);
        }

        // 2. Build the clinic with its default week
        var clinic = Clinic.Create(createDto.Name, createDto.Address, clock.GetUtcNow());

        // 3. Stage the insert
        await patientBookingDbContext.Clinics.AddAsync(clinic, ct);

        // 4. Commit to DB
        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return ClinicErrors.NameTaken(createDto.Name);
        }

        // 5. Evict cached catalog reads (after the commit, never before)
        await cacheInvalidator.InvalidateAsync(clinic.Id);

        // 6. Map back to response DTO
        return new Success<GetClinicDto>(ClinicMapper.ToGetClinicDto(clinic));
    }
}
