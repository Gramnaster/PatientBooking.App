using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy). Separate from the
// patient routes under /api/Booking, which are scoped to the caller's own bookings.
internal sealed class CreateClinicBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/clinic/{clinicId:int}/booking", HandleAsync)
            .WithName("CreateClinicBooking")
            .WithSummary("Books an appointment for a patient at the clinic.")
            .WithDescription(
                "Creates a booking on behalf of a patient at the specified clinic. Accessible to Admins for any clinic or Employees for their assigned clinic. Requires a unique Idempotency-Key header. Returns 400 on validation or past-slot errors (bookings.appointment-in-past), 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, 404 when the patient or clinic does not exist (bookings.patient-not-found, clinics.not-found), and 409 when the clinic is closed (bookings.clinic-closed) or the slot is already booked (bookings.slot-unavailable)."
            )
            .WithTags("ClinicBooking")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic where the appointment is booked.")] int clinicId,
        [FromHeader(Name = "Idempotency-Key")][Description("Client-generated unique key preventing duplicate booking creation on retries.")] string idempotencyKey,
        [FromBody][Description("Target patient identifier and future appointment start time aligned to :00, :15, :30 or :45 UTC.")] CreateBookingForPatientDto dto,
        CreateClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, dto, idempotencyKey, ct));
}
