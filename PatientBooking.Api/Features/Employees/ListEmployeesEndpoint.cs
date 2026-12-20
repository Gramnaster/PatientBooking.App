using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.ListEmployees;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Employees;

internal sealed class ListEmployeesEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Employees", HandleAsync)
            .WithName("ListEmployees")
            .WithSummary("Lists employees (Admin).")
            .WithDescription(
                "Lists all employees and their assigned clinics. Requires the Admin role. Returns 401 when unauthenticated and 403 when lacking the Admin role."
            )
            .WithTags("Employees")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<IReadOnlyList<GetEmployeeDto>>, ProblemHttpResult>> HandleAsync(
        ListEmployeesHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
