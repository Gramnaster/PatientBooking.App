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
            .WithTags("ClinicBooking")
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        int clinicId,
        int id,
        GetClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, id, ct));
}
