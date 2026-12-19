using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetClinic;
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
            .WithTags("Clinic")
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<GetClinicDto>, ProblemHttpResult>> HandleAsync(
        int id,
        GetClinicHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
