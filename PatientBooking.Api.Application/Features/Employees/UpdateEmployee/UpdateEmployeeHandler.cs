using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

public sealed class UpdateEmployeeHandler(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public async Task<Outcome> HandleAsync(int id, UpdateEmployeeDto updateDto, CancellationToken ct)
    {
        Employee? employee = await patientBookingDbContext.Employees.FirstOrDefaultAsync(
            e => e.Id == id && e.DeletedAtUtc == null,
            ct
        );

        if (employee is null)
        {
            return EmployeeErrors.NotFound(id);
        }

        bool clinicExists = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == updateDto.ClinicId && c.DeletedAtUtc == null,
            ct
        );

        if (!clinicExists)
        {
            return EmployeeErrors.ClinicNotFound;
        }

        employee.ClinicId = updateDto.ClinicId;
        employee.UpdatedAtUtc = clock.GetUtcNow();

        await patientBookingDbContext.SaveChangesAsync(ct);

        return Success.Instance;
    }
}
