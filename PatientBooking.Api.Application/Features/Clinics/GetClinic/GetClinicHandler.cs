using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.GetClinic;

public sealed class GetClinicHandler(
    IServiceScopeFactory scopeFactory,
    HybridCache cache,
    ILogger<GetClinicHandler> logger
)
{
    public async Task<Outcome<GetClinicDto>> HandleAsync(int clinicId, CancellationToken ct)
    {
        // Only the public, non-PII projection is cached; a missing clinic is never cached.
        GetClinicDto? clinic = await cache.GetOrCreateUnlessNullAsync(
            logger,
            ClinicCacheKeys.ClinicKey(clinicId),
            [ClinicCacheKeys.AllTag],
            (scopeFactory, clinicId),
            static async (state, token) =>
            {
                // Own scope: the factory is shared by concurrent callers and outlives this request's DbContext.
                await using AsyncServiceScope scope = state.scopeFactory.CreateAsyncScope();
                IPatientBookingDbContext db = scope.ServiceProvider.GetRequiredService<IPatientBookingDbContext>();

                return await db
                    .Clinics
                    .AsNoTracking()
                    .Where(c => c.Id == state.clinicId && c.DeletedAtUtc == null)
                    .ProjectToGetClinicDto()
                    .FirstOrDefaultAsync(token);
            },
            ct
        );

        if (clinic is null)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        return new Success<GetClinicDto>(clinic);
    }
}
