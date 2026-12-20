using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Employees.DeleteEmployee;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Employees;

internal sealed class DeleteEmployeeEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/Employees/{id:int}", HandleAsync)
            .WithName("DeleteEmployee")
            .WithSummary("Deletes an employee (Admin).")
            .WithDescription(
                "Deletes an employee profile and its associated identity account. Requires the Admin role. Returns 400 when identity rejects the deletion (employees.identity-rejected), 401 when unauthenticated, 403 when lacking the Admin role, and 404 when the employee or account does not exist (employees.not-found, employees.account-not-found)."
            )
            .WithTags("Employees")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Employee identifier to delete.")] int id,
        DeleteEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, ct));
}
