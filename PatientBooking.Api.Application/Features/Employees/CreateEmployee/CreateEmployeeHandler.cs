using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Identifiers;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Employees.CreateEmployee;

public sealed class CreateEmployeeHandler(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    TimeProvider clock
)
{
    public async Task<Outcome<GetEmployeeDto>> HandleAsync(CreateEmployeeDto createDto, CancellationToken ct)
    {
        bool clinicExists = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == createDto.ClinicId && c.DeletedAtUtc == null,
            ct
        );

        if (!clinicExists)
        {
            return EmployeeErrors.ClinicNotFound;
        }

        ApplicationUser user = new()
        {
            Email = createDto.Email,
            UserName = createDto.Email,
            FirstName = createDto.FirstName,
            LastName = createDto.LastName,
            // No need to click email confirmation for employees
            EmailConfirmed = true,
            CreatedAtUtc = clock.GetUtcNow(),
        };

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        IdentityResult createResult = await userManager.CreateAsync(user, createDto.Password);

        if (!createResult.Succeeded)
        {
            return EmployeeErrors.IdentityRejected(createResult.Errors);
        }

        // EmployeeNumber needs employee.Id, which only exists once row has been saved
        Employee employee = new() { UserId = user.Id, ClinicId = createDto.ClinicId, CreatedAtUtc = clock.GetUtcNow() };
        patientBookingDbContext.Employees.Add(employee);

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);

            employee.EmployeeNumber = IdentifierCodeEncoder.Encode(
                employee.Id,
                IdentifierCodeEncoder.EmployeeNumberShape
            );
            await patientBookingDbContext.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return EmployeeErrors.ProfileConflict;
        }

        GetEmployeeDto getEmployeeDto = new()
        {
            Id = employee.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            EmployeeNumber = employee.EmployeeNumber,
            ClinicId = employee.ClinicId.Value,
        };

        return new Success<GetEmployeeDto>(getEmployeeDto);
    }
}
