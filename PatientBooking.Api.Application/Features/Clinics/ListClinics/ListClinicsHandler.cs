using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Clinics.ListClinics;

public sealed class ListClinicsHandler(IServiceScopeFactory scopeFactory, HybridCache cache)
{
    public async Task<Outcome<IReadOnlyList<GetClinicDto>>> HandleAsync(CancellationToken ct)
    {
        // Only the public, non-PII projection is cached; an empty catalog is a valid (cacheable) list.
        List<GetClinicDto> clinics = await cache.GetOrCreateAsync(
            ClinicCacheKeys.ListKey,
            scopeFactory,
            static async (factory, token) =>
            {
                // Own scope: the factory is shared by concurrent callers and outlives this request's DbContext.
                await using AsyncServiceScope scope = factory.CreateAsyncScope();
                IPatientBookingDbContext db = scope.ServiceProvider.GetRequiredService<IPatientBookingDbContext>();

                return await db
                    .Clinics
                    .AsNoTracking()
                    .Where(c => c.DeletedAtUtc == null)
                    .Select(c => new GetClinicDto(c.Id, c.Name, c.Address))
                    .ToListAsync(token);
            },
            tags: [ClinicCacheKeys.AllTag],
            cancellationToken: ct
        );

        return new Success<IReadOnlyList<GetClinicDto>>(clinics);
    }
}
