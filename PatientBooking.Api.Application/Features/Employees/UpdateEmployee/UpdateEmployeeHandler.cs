using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

public sealed class UpdateEmployeeHandler(
    IPatientBookingDbContext patientBookingDbContext,
    IUserConnectionRevoker connectionRevoker,
    TimeProvider clock
)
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

        bool clinicChanged = employee.ClinicId != updateDto.ClinicId;
        employee.ClinicId = updateDto.ClinicId;
        employee.UpdatedAtUtc = clock.GetUtcNow();

        await patientBookingDbContext.SaveChangesAsync(ct);

        // Live connections still belong to the old clinic's group. The change is committed, so no request token.
        if (clinicChanged)
        {
            await connectionRevoker.RevokeUserConnectionsAsync(employee.UserId, CancellationToken.None);
        }

        return Success.Instance;
    }
}
