using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.StartConsultation;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy).
internal sealed class StartConsultationEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/clinic/{clinicId:int}/booking/{bookingId:int}/start", HandleAsync)
            .WithName("StartConsultation")
            .WithSummary("Starts the consultation for one of a clinic's bookings.")
            .WithDescription(
                "Moves a CheckedIn booking to InConsultation and removes it from the waiting queue. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for invalid route identifiers, 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, 404 when the booking is not found (bookings.not-found), and 409 when the booking's status does not allow it (bookings.invalid-status-transition) or another change got there first (database.concurrency-conflict)."
            )
            .WithTags("ClinicBooking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<BookingLifecycleDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic owning the booking.")] int clinicId,
        [Description("Booking identifier to start the consultation for.")] int bookingId,
        StartConsultationHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, bookingId, ct));
}
