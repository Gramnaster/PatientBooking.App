using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetClinic;
using PatientBooking.Api.Caching;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class GetClinicEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Clinic/{id:int}", HandleAsync)
            .WithName("GetClinic")
            .WithSummary("Gets a clinic.")
            .WithDescription(
                "Returns public details for a single clinic. Returns 400 for an invalid clinic id and 404 when the clinic does not exist (clinics.not-found)."
            )
            .WithTags("Clinic")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AllowAnonymous()
            .AddEndpointFilter<StrongEtagEndpointFilter>()
            .CacheOutput(ClinicCatalogOutputCachePolicy.Name);
    }

    private static async Task<Results<Ok<GetClinicDto>, ProblemHttpResult>> HandleAsync(
        [Description("Clinic identifier to retrieve.")] int id,
        GetClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
