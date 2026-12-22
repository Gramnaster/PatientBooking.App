using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.CancelClinicBooking;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy). Separate from the
// patient routes under /api/Booking, which are scoped to the caller's own bookings.
internal sealed class CancelClinicBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/clinic/{clinicId:int}/booking/{id:int}", HandleAsync)
            .WithName("CancelClinicBooking")
            .WithSummary("Cancels one of a clinic's bookings.")
            .WithDescription(
                "Cancels a booking belonging to the specified clinic. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for invalid route identifiers, 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, 404 when the booking is not found (bookings.not-found), and 409 when already cancelled (bookings.already-cancelled), the booking's status no longer allows cancelling (bookings.invalid-status-transition), or the cancellation window has closed (bookings.cancellation-window-closed)."
            )
            .WithTags("ClinicBooking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic owning the booking.")] int clinicId,
        [Description("Booking identifier to cancel.")] int id,
        CancelClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(clinicId, id, ct));
}
