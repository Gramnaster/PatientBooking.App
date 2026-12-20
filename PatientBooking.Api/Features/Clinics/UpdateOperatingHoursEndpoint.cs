using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class UpdateOperatingHoursEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPut("/api/Clinic/{id:int}/operating-hours", HandleAsync)
            .WithName("UpdateOperatingHours")
            .WithSummary("Replaces a clinic's weekly operating hours (Admin).")
            .WithDescription(
                "Replaces the full seven-day operating hours schedule for a clinic. Requires the Admin role. Returns 400 on validation or schedule errors (clinics.operating-hours-incomplete-week, clinics.operating-hours-partial, clinics.operating-hours-out-of-order), 401 when unauthenticated, 403 when lacking the Admin role, and 404 when the clinic does not exist (clinics.not-found)."
            )
            .WithTags("Clinic")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Clinic identifier whose operating hours to replace.")] int id,
        [FromBody][Description("Complete seven-day weekly operating hours schedule.")] IReadOnlyList<UpdateClinicOperatingHoursDto> days,
        UpdateOperatingHoursHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, days, ct));
}
