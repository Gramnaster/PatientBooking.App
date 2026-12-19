using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Employees.GetEmployee;

public sealed class GetEmployeeHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<GetEmployeeDto>> HandleAsync(int id, CancellationToken ct)
    {
        GetEmployeeDto? employee = await patientBookingDbContext
            .Employees
            .AsNoTracking()
            .Where(e => e.Id == id && e.DeletedAtUtc == null)
            .ProjectToGetEmployeeDto()
            .FirstOrDefaultAsync(ct);

        if (employee is null)
        {
            return EmployeeErrors.NotFound(id);
        }

        return new Success<GetEmployeeDto>(employee);
    }
}
