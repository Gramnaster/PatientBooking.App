using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBooking;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy). Separate from the
// patient routes under /api/Booking, which are scoped to the caller's own bookings.
internal sealed class GetClinicBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/clinic/{clinicId:int}/booking/{id:int}", HandleAsync)
            .WithName("GetClinicBooking")
            .WithSummary("Gets one of a clinic's bookings.")
            .WithDescription(
                "Returns a single booking belonging to the specified clinic. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for invalid route identifiers, 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, and 404 when the booking is not found (bookings.not-found)."
            )
            .WithTags("ClinicBooking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic owning the booking.")] int clinicId,
        [Description("Booking identifier to retrieve.")] int id,
        GetClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, id, ct));
}
