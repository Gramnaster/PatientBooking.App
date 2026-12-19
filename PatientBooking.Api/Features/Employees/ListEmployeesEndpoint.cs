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
            .WithTags("Employees")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<IReadOnlyList<GetEmployeeDto>>, ProblemHttpResult>> HandleAsync(
        ListEmployeesHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
