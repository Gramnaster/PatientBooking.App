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
            .WithTags("Booking")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>
    /// Cancels one of the caller's own bookings, freeing the appointment slot for others to book.
    /// </summary>
    /// <param name="id">
    /// The booking's own identifier (from <c>id</c> in a list/detail/creation response) - not the
    /// <c>bookingNumber</c> label.
    /// </param>
    /// <param name="handler">The CancelBooking slice handler.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <response code="204">Cancelled.</response>
    /// <response code="404">No such booking, it belongs to another patient, or it was already cancelled.</response>
    /// <response code="409">Less than 6 hours remain before the appointment - too late to cancel.</response>
    internal static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id,
        CancelBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
