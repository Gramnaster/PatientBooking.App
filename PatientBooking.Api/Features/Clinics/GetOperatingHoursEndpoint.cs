using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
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
            .WithTags("Clinic")
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<IReadOnlyList<GetClinicOperatingHoursDto>>, ProblemHttpResult>> HandleAsync(
        int id,
        GetOperatingHoursHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(id, ct));
}
