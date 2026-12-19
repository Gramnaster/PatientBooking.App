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
            .WithTags("Employees")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin" });
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        int id,
        [FromBody] UpdateEmployeeDto updateDto,
        UpdateEmployeeHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(id, updateDto, ct));
}
