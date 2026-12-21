using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.ListClinics;
using PatientBooking.Api.Caching;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Clinics;

internal sealed class ListClinicsEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/Clinic", HandleAsync)
            .WithName("ListClinics")
            .WithSummary("Lists clinics.")
            .WithDescription("Returns all active clinics available for browsing and booking.")
            .WithTags("Clinic")
            .AllowAnonymous()
            .AddEndpointFilter<StrongEtagEndpointFilter>()
            .CacheOutput(ClinicCatalogOutputCachePolicy.Name);
    }

    private static async Task<Results<Ok<IReadOnlyList<GetClinicDto>>, ProblemHttpResult>> HandleAsync(
        ListClinicsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
