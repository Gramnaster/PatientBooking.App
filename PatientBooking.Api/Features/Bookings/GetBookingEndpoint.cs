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
            .WithTags("Booking")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Gets one of the caller's own bookings.</summary>
    /// <param name="id">The booking's own identifier, as returned in <c>id</c> by the other booking endpoints.</param>
    /// <param name="handler">The GetBooking slice handler.</param>
    /// <param name="ct">Cancellation token.</param>
    internal static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        int id,
        GetBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
