using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Employees;

internal sealed class CreateEmployeeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Employees", HandleAsync)
            .WithName("CreateEmployee")
            .WithSummary("Creates an employee account assigned to a clinic (Admin).")
            .WithDescription(
                "Creates an employee account and assigns it to the specified clinic. Requires the Admin role. Returns 400 on validation or identity errors (employees.identity-rejected), 401 when unauthenticated, 403 when lacking the Admin role, 404 when the clinic does not exist (employees.clinic-not-found), and 409 on a profile conflict (employees.profile-conflict)."
            )
            .WithTags("Employees")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<GetEmployeeDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Employee account details and assigned clinic identifier.")] CreateEmployeeDto createDto,
        CreateEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(createDto, ct));
}
