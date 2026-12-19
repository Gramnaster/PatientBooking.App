using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Bookings.CancelClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBookings;
using PatientBooking.Api.AuthorizationFilters;

namespace PatientBooking.Api.Controllers;

// Employee access has their own ClinicId by AdminOrEmployeeAttribute
// Admins reach every clinic. Separate from BookingController, which is
// for patients scoped to caller's own bookings
[Route("api/clinic/{clinicId:int}/booking")]
[ApiController]
[Authorize]
[AdminOrEmployee]
public class ClinicBookingController : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<GetBookingDto>>> ListBookingsByClinicAsync(
        int clinicId,
        [FromServices] GetClinicBookingsHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(clinicId, ct);
        return ToActionResult(result);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<GetBookingDto>> GetBookingAsync(
        int clinicId,
        int id,
        [FromServices] GetClinicBookingHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(clinicId, id, ct);
        return ToActionResult(result);
    }

    [HttpPost]
    public async Task<ActionResult<GetBookingDto>> CreateBookingAsync(
        int clinicId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        CreateBookingForPatientDto dto,
        [FromServices] CreateClinicBookingHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(clinicId, dto, idempotencyKey, ct);
        return ToActionResult(result);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> CancelBookingAsync(
        int clinicId,
        int id,
        [FromServices] CancelClinicBookingHandler handler,
        CancellationToken ct
    )
    {
        var result = await handler.HandleAsync(clinicId, id, ct);
        return ToActionResult(result);
    }
}
