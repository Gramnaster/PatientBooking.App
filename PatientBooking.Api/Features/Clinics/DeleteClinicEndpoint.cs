using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.DeleteClinic;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class DeleteClinicEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Clinic/{id:int}", HandleAsync)
            .WithName("DeleteClinic")
            .WithSummary("Deletes a clinic (Admin).")
            .WithTags("Clinic")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id,
        DeleteClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
