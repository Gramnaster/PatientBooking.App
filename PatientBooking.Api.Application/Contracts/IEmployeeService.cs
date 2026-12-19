using System;
using System.Collections.Generic;
using System.Text;
using PatientBooking.Api.Application.DTOs.Employee;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Contracts;

public interface IEmployeeService
{
    Task<Outcome<IReadOnlyList<GetEmployeeDto>>> GetEmployeesAsync(CancellationToken ct);
    Task<Outcome<GetEmployeeDto>> GetEmployeeAsync(int id, CancellationToken ct);
    Task<Outcome<GetEmployeeDto>> CreateEmployeeAsync(CreateEmployeeDto createDto, CancellationToken ct);
    Task<Outcome> UpdateEmployeeAsync(int id, UpdateEmployeeDto updateDto, CancellationToken ct);
    Task<Outcome> DeleteEmployeeAsync(int id, CancellationToken ct);
}
