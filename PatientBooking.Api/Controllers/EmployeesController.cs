using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Application.Features.Employees.DeleteEmployee;
using PatientBooking.Api.Application.Features.Employees.GetEmployee;
using PatientBooking.Api.Application.Features.Employees.ListEmployees;
using PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

namespace PatientBooking.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class EmployeesController : BaseApiController
{
    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<IReadOnlyList<GetEmployeeDto>>> GetEmployeesAsync(
        [FromServices] ListEmployeesHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpGet("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<GetEmployeeDto>> GetEmployeeAsync(
        int id,
        [FromServices] GetEmployeeHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, ct);
        return ToActionResult(result);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<GetEmployeeDto>> CreateEmployeeAsync(
        CreateEmployeeDto createDto,
        [FromServices] CreateEmployeeHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(createDto, ct);
        return ToActionResult(result);
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateEmployeeAsync(
        int id,
        UpdateEmployeeDto updateDto,
        [FromServices] UpdateEmployeeHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, updateDto, ct);
        return ToActionResult(result);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteEmployeeAsync(
        int id,
        [FromServices] DeleteEmployeeHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, ct);
        return ToActionResult(result);
    }
}
