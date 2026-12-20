using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.GetEmployee;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Employees;

internal sealed class GetEmployeeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Employees/{id:int}", HandleAsync)
            .WithName("GetEmployee")
            .WithSummary("Gets an employee (Admin).")
            .WithDescription(
                "Returns details for a single employee. Requires the Admin role. Returns 400 for an invalid employee id, 401 when unauthenticated, 403 when lacking the Admin role, and 404 when the employee does not exist (employees.not-found)."
            )
            .WithTags("Employees")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<GetEmployeeDto>, ProblemHttpResult>> HandleAsync(
        [Description("Employee identifier to retrieve.")] int id,
        GetEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
