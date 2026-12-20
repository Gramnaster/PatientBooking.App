using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Employees.UpdateEmployee;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Employees;

internal sealed class UpdateEmployeeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPut("/api/Employees/{id:int}", HandleAsync)
            .WithName("UpdateEmployee")
            .WithSummary("Moves an employee to another clinic (Admin).")
            .WithDescription(
                "Reassigns an existing employee to a different clinic. Requires the Admin role. Returns 400 on validation errors, 401 when unauthenticated, 403 when lacking the Admin role, and 404 when the employee or target clinic does not exist (employees.not-found, employees.clinic-not-found)."
            )
            .WithTags("Employees")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Employee identifier to update.")] int id,
        [FromBody][Description("Target clinic identifier for the employee.")] UpdateEmployeeDto updateDto,
        UpdateEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, updateDto, ct));
}
