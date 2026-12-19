using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Contracts;
using PatientBooking.Api.Application.DTOs.Employee;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Mappers;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Services;

public sealed class EmployeeService(
    UserManager<ApplicationUser> userManager,
    IPatientBookingDbContext patientBookingDbContext,
    TimeProvider clock
) : IEmployeeService
{
    public async Task<Outcome<IReadOnlyList<GetEmployeeDto>>> GetEmployeesAsync(CancellationToken ct)
    {
        List<GetEmployeeDto> employees = await patientBookingDbContext
            .Employees
            .AsNoTracking()
            .Where(e => e.DeletedAtUtc == null)
            .ProjectToGetEmployeeDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetEmployeeDto>>(employees);
    }

    public async Task<Outcome<GetEmployeeDto>> GetEmployeeAsync(int id, CancellationToken ct)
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

    public async Task<Outcome<GetEmployeeDto>> CreateEmployeeAsync(CreateEmployeeDto createDto, CancellationToken ct)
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

    public async Task<Outcome> UpdateEmployeeAsync(int id, UpdateEmployeeDto updateDto, CancellationToken ct)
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

    public async Task<Outcome> DeleteEmployeeAsync(int id, CancellationToken ct)
    {
        Employee? employee = await patientBookingDbContext.Employees.FirstOrDefaultAsync(
            e => e.Id == id && e.DeletedAtUtc == null,
            ct
        );

        if (employee is null)
        {
            return EmployeeErrors.NotFound(id);
        }

        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);
        var user = await userManager.FindByIdAsync(employee.UserId);
        if (user is null)
            return EmployeeErrors.AccountNotFound;

        var now = clock.GetUtcNow();
        user.UpdatedAtUtc = now;
        user.DeletedAtUtc = now;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;

        var updateResult = await userManager.UpdateSecurityStampAsync(user);
        if (!updateResult.Succeeded)
            return EmployeeErrors.IdentityRejected(updateResult.Errors);

        var tokens = await patientBookingDbContext
            .RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
            .ToListAsync(ct);
        foreach (var token in tokens)
            token.Revoke(now);

        employee.UpdatedAtUtc = now;
        employee.DeletedAtUtc = now;
        await patientBookingDbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Success.Instance;
    }
}
