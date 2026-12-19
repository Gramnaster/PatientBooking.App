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
            .WithTags("Employees")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<Ok<GetEmployeeDto>, ProblemHttpResult>> HandleAsync(
        [FromBody] CreateEmployeeDto createDto,
        CreateEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(createDto, ct));
}
