using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class CreateClinicEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Clinic", HandleAsync)
            .WithName("CreateClinic")
            .WithSummary("Creates a clinic (Admin).")
            .WithDescription(
                "Creates a new clinic. Requires the Admin role. Returns 400 on validation errors, 401 when unauthenticated, 403 when lacking the Admin role, and 409 when a clinic with the same name already exists (clinics.name-taken)."
            )
            .WithTags("Clinic")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<GetClinicDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Clinic name and address details.")] CreateClinicDto createDto,
        CreateClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(createDto, ct));
}
