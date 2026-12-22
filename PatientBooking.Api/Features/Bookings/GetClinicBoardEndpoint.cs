using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy).
internal sealed class GetClinicBoardEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/clinic/{clinicId:int}/board", HandleAsync)
            .WithName("GetClinicBoard")
            .WithSummary("Returns a clinic's appointment board for one day.")
            .WithDescription(
                "Lists the day's bookings, including no-shows but not cancellations, with each booking's status and waiting-queue position. Carries no patient details. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for an invalid clinic identifier or a missing or malformed date, 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, and 404 when the clinic is not found (clinics.not-found)."
            )
            .WithTags("ClinicBooking")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    private static async Task<Results<Ok<ClinicBoardDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic.")] int clinicId,
        [FromQuery][Description("UTC date of the board, as yyyy-MM-dd.")] DateOnly date,
        GetClinicBoardHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, date, ct));
}
