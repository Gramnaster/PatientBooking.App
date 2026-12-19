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
            .WithTags("Clinic")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id,
        [FromBody] IReadOnlyList<UpdateClinicOperatingHoursDto> days,
        UpdateOperatingHoursHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, days, ct));
}
