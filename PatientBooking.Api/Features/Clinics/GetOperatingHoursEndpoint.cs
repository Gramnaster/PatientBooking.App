using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Caching;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class GetOperatingHoursEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Clinic/{id:int}/operating-hours", HandleAsync)
            .WithName("GetOperatingHours")
            .WithSummary("Lists a clinic's weekly operating hours.")
            .WithDescription(
                "Returns the weekly operating hours schedule for the specified clinic. Returns 400 for an invalid clinic id and 404 when the clinic does not exist (clinics.not-found)."
            )
            .WithTags("Clinic")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AllowAnonymous()
            .AddEndpointFilter<StrongEtagEndpointFilter>()
            .CacheOutput(ClinicCatalogOutputCachePolicy.Name);
    }

    private static async Task<Results<Ok<IReadOnlyList<GetClinicOperatingHoursDto>>, ProblemHttpResult>> HandleAsync(
        [Description("Clinic identifier whose operating hours to list.")] int id,
        GetOperatingHoursHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
