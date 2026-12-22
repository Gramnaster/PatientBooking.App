using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.CancelBooking;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

internal sealed class CancelBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Booking/{id:int}", HandleAsync)
            .WithName("CancelBooking")
            .WithSummary("Cancels one of the caller's own bookings, freeing the appointment slot for others to book.")
            .WithDescription(
                "Cancels one of the authenticated Patient's own bookings and frees the slot. Returns 400 for an invalid booking id, 401 when unauthenticated, 403 without a Patient profile (bookings.patient-profile-missing), 404 when the booking does not exist or belongs to another patient (bookings.not-found), and 409 when already cancelled (bookings.already-cancelled), the booking's status no longer allows cancelling (bookings.invalid-status-transition), or less than 6 hours remain (bookings.cancellation-window-closed)."
            )
            .WithTags("Booking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Cancels one of the caller's own bookings, freeing the appointment slot for others to book.</summary>
    /// <param name="id">The booking's own identifier (from <c>id</c> in a list/detail/creation response) - not the <c>bookingNumber</c> label.</param>
    /// <param name="handler">The CancelBooking slice handler.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <response code="204">Cancelled.</response>
    /// <response code="404">No such booking or it belongs to another patient.</response>
    /// <response code="409">Already cancelled, past check-in, or less than 6 hours remain before the appointment.</response>
    internal static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Booking identifier to cancel (the booking id, not bookingNumber).")] int id,
        CancelBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
