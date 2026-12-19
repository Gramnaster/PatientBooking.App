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
            .WithTags("ClinicBooking")
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int clinicId,
        int id,
        CancelClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(clinicId, id, ct));
}
