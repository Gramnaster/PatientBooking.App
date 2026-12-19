using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Clinics.ListClinics;

public sealed class ListClinicsHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<IReadOnlyList<GetClinicDto>>> HandleAsync(CancellationToken ct)
    {
        List<GetClinicDto> query = await patientBookingDbContext
            .Clinics
            .AsNoTracking()
            .Where(c => c.DeletedAtUtc == null)
            .Select(c => new GetClinicDto(c.Id, c.Name, c.Address))
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetClinicDto>>(query);
    }
}
