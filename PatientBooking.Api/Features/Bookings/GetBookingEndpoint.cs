using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.GetBooking;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

internal sealed class GetBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Booking/{id:int}", HandleAsync)
            .WithName("GetBooking")
            .WithSummary("Gets one of the caller's own bookings.")
            .WithDescription(
                "Returns a single booking belonging to the authenticated Patient. Returns 400 for an invalid booking id, 401 when unauthenticated, 403 without a Patient profile (bookings.patient-profile-missing), and 404 when the booking does not exist or belongs to another patient (bookings.not-found)."
            )
            .WithTags("Booking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Gets one of the caller's own bookings.</summary>
    /// <param name="id">The booking's own identifier, as returned in <c>id</c> by the other booking endpoints.</param>
    /// <param name="handler">The GetBooking slice handler.</param>
    /// <param name="ct">Cancellation token.</param>
    internal static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [Description("Booking identifier (the booking id, not bookingNumber).")] int id,
        GetBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
