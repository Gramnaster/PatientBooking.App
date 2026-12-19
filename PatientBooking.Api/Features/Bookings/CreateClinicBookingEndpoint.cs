using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy). Separate from the
// patient routes under /api/Booking, which are scoped to the caller's own bookings.
internal sealed class CreateClinicBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/clinic/{clinicId:int}/booking", HandleAsync)
            .WithName("CreateClinicBooking")
            .WithSummary("Books an appointment for a patient at the clinic.")
            .WithTags("ClinicBooking")
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        int clinicId,
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        [FromBody] CreateBookingForPatientDto dto,
        CreateClinicBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, dto, idempotencyKey, ct));
}
