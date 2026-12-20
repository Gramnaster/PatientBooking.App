using System.ComponentModel;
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
            .WithDescription(
                "Deletes the specified clinic. Requires the Admin role. Returns 400 for an invalid clinic id, 401 when unauthenticated, 403 when lacking the Admin role, and 404 when the clinic does not exist (clinics.not-found)."
            )
            .WithTags("Clinic")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Clinic identifier to delete.")] int id,
        DeleteClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
