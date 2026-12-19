using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Contracts;
using PatientBooking.Api.Application.DTOs.Clinic;
using PatientBooking.Api.Application.Mappers;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Services;

public class ClinicServices(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock) : IClinicService
{
    public async Task<Outcome<IReadOnlyList<GetClinicDto>>> GetClinicsAsync(CancellationToken ct)
    {
        List<GetClinicDto> query = await patientBookingDbContext
            .Clinics
            .AsNoTracking()
            .Where(c => c.DeletedAtUtc == null)
            .Select(c => new GetClinicDto(c.Id, c.Name, c.Address))
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetClinicDto>>(query);
    }

    public async Task<Outcome<GetClinicDto>> GetClinicAsync(int clinicId, CancellationToken ct)
    {
        GetClinicDto? clinic = await patientBookingDbContext
            .Clinics
            .AsNoTracking()
            .Where(c => c.Id == clinicId && c.DeletedAtUtc == null)
            .ProjectToGetClinicDto()
            .FirstOrDefaultAsync(ct);

        if (clinic is null)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        return new Success<GetClinicDto>(clinic);
    }

    public async Task<Outcome<GetClinicDto>> CreateClinicAsync(CreateClinicDto createDto, CancellationToken ct)
    {
        // 1. Check if it exists already.
        if (await ClinicExistsAsync(createDto.Name, excludingId: null, ct))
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

        // 5. Map back to response DTO
        return new Success<GetClinicDto>(ClinicMapper.ToGetClinicDto(clinic));
    }

    public async Task<Outcome> UpdateClinicAsync(int id, UpdateClinicDto updateDto, CancellationToken ct)
    {
        // Load entity to track -> Check if found
        Clinic? clinic = await patientBookingDbContext.Clinics.FirstOrDefaultAsync(
            c => c.Id == id && c.DeletedAtUtc == null,
            ct
        );

        if (clinic is null)
        {
            return ClinicErrors.NotFound(id);
        }

        if (await ClinicExistsAsync(updateDto.Name, excludingId: id, ct))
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

        return Success.Instance;
    }

    public async Task<Outcome> DeleteClinicAsync(int id, CancellationToken ct)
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

        return Success.Instance;
    }
    public async Task<Outcome<IReadOnlyList<GetClinicOperatingHoursDto>>> GetOperatingHoursAsync(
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
    public async Task<Outcome> UpdateOperatingHoursAsync(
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

        return Success.Instance;
    }

    private Task<bool> ClinicExistsAsync(string name, int? excludingId, CancellationToken ct)
    {
        return patientBookingDbContext
            .Clinics
            .Where(c => c.DeletedAtUtc == null && (excludingId == null || c.Id != excludingId))
            .AnyAsync(c => c.Name.Trim() == name.Trim(), ct);
    }
}
