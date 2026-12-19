using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.GetClinic;

public sealed class GetClinicHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<GetClinicDto>> HandleAsync(int clinicId, CancellationToken ct)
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
}
