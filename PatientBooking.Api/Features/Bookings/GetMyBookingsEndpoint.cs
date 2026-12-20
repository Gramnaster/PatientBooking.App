using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.GetMyBookings;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

internal sealed class GetMyBookingsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Booking", HandleAsync)
            .WithName("GetMyBookings")
            .WithSummary("Lists the caller's own bookings, most recent appointment first.")
            .WithDescription(
                "Lists all bookings belonging to the authenticated Patient, ordered from most recent appointment first. Returns 401 when unauthenticated and 403 without a Patient profile (bookings.patient-profile-missing)."
            )
            .WithTags("Booking")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Lists the caller's own bookings, most recent appointment first.</summary>
    /// <returns>
    /// Each entry's <c>id</c> is the booking's own identifier - use it, not <c>bookingNumber</c> or
    /// <c>patientId</c>, to get or cancel the booking at <c>/api/Booking/{id}</c>.
    /// </returns>
    internal static async Task<Results<Ok<IReadOnlyList<GetBookingDto>>, ProblemHttpResult>> HandleAsync(
        GetMyBookingsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
