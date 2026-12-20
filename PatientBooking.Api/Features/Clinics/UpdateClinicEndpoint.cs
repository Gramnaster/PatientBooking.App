using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class UpdateClinicEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPut("/api/Clinic/{id:int}", HandleAsync)
            .WithName("UpdateClinic")
            .WithSummary("Updates a clinic's name and address (Admin).")
            .WithDescription(
                "Updates the name and address of an existing clinic. Requires the Admin role. Returns 400 on validation errors, 401 when unauthenticated, 403 when lacking the Admin role, 404 when the clinic does not exist (clinics.not-found), and 409 when the new name is already taken (clinics.name-taken)."
            )
            .WithTags("Clinic")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Clinic identifier to update.")] int id,
        [FromBody][Description("Updated clinic name and address details.")] UpdateClinicDto updateDto,
        UpdateClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, updateDto, ct));
}
