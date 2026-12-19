using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Employees.ListEmployees;

public sealed class ListEmployeesHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<IReadOnlyList<GetEmployeeDto>>> HandleAsync(CancellationToken ct)
    {
        List<GetEmployeeDto> employees = await patientBookingDbContext
            .Employees
            .AsNoTracking()
            .Where(e => e.DeletedAtUtc == null)
            .ProjectToGetEmployeeDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetEmployeeDto>>(employees);
    }
}
