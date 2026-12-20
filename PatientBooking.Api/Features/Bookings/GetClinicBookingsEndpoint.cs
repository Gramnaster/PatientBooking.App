using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBookings;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy). Separate from the
// patient routes under /api/Booking, which are scoped to the caller's own bookings.
internal sealed class GetClinicBookingsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/clinic/{clinicId:int}/booking", HandleAsync)
            .WithName("GetClinicBookings")
            .WithSummary("Lists a clinic's bookings.")
            .WithDescription(
                "Lists all bookings for the specified clinic. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for an invalid clinic id, 401 when unauthenticated, and 403 when lacking Admin or clinic Employee access."
            )
            .WithTags("ClinicBooking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<IReadOnlyList<GetBookingDto>>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic whose bookings to list.")] int clinicId,
        GetClinicBookingsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, ct));
}
