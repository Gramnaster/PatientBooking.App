using System;
using System.Collections.Generic;
using System.Text;
using PatientBooking.Api.Application.DTOs.Clinic;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Contracts;

public interface IClinicService
{
    Task<Outcome<IReadOnlyList<GetClinicDto>>> GetClinicsAsync(CancellationToken ct);
    Task<Outcome<GetClinicDto>> GetClinicAsync(int clinicId, CancellationToken ct);
    Task<Outcome<GetClinicDto>> CreateClinicAsync(CreateClinicDto createDto, CancellationToken ct);
    Task<Outcome> UpdateClinicAsync(int id, UpdateClinicDto updateDto, CancellationToken ct);
    Task<Outcome> DeleteClinicAsync(int id, CancellationToken ct);
    Task<Outcome<IReadOnlyList<GetClinicOperatingHoursDto>>> GetOperatingHoursAsync(int clinicId, CancellationToken ct);
    Task<Outcome> UpdateOperatingHoursAsync(
        int clinicId,
        IReadOnlyList<UpdateClinicOperatingHoursDto> days,
        CancellationToken ct
    );
}
