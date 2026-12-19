using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.DeleteClinic;
using PatientBooking.Api.Application.Features.Clinics.GetClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.ListClinics;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;

namespace PatientBooking.Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class ClinicController : BaseApiController
{
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IReadOnlyList<GetClinicDto>>> GetClinicsAsync(
        [FromServices] ListClinicsHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpGet("{id:int}")]
    [AllowAnonymous]
    public async Task<ActionResult<GetClinicDto>> GetClinicAsync(
        int id,
        [FromServices] GetClinicHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, ct);
        return ToActionResult<GetClinicDto>(result);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<GetClinicDto>> CreateClinicAsync(
        CreateClinicDto createDto,
        [FromServices] CreateClinicHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(createDto, ct);
        return ToActionResult(result);
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateClinicAsync(
        int id,
        UpdateClinicDto updateDto,
        [FromServices] UpdateClinicHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, updateDto, ct);
        return ToActionResult(result);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteClinicAsync(
        int id,
        [FromServices] DeleteClinicHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, ct);
        return ToActionResult(result);
    }

    [HttpGet("{id:int}/operating-hours")]
    [AllowAnonymous]
    public async Task<ActionResult<IReadOnlyList<GetClinicOperatingHoursDto>>> GetOperatingHoursAsync(
        int id,
        [FromServices] GetOperatingHoursHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, ct);
        return ToActionResult(result);
    }

    [HttpPut("{id:int}/operating-hours")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateOperatingHoursAsync(
        int id,
        IReadOnlyList<UpdateClinicOperatingHoursDto> days,
        [FromServices] UpdateOperatingHoursHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(id, days, ct);
        return ToActionResult(result);
    }
}
