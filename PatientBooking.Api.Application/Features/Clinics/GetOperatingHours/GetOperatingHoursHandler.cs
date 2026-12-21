using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

public sealed class GetOperatingHoursHandler(
    IServiceScopeFactory scopeFactory,
    HybridCache cache,
    ILogger<GetOperatingHoursHandler> logger
)
{
    public async Task<Outcome<IReadOnlyList<GetClinicOperatingHoursDto>>> HandleAsync(
        int clinicId,
        CancellationToken ct
    )
    {
        // Only the public, non-PII hours are cached; a missing clinic is never cached.
        List<GetClinicOperatingHoursDto>? hours = await cache.GetOrCreateUnlessNullAsync(
            logger,
            ClinicCacheKeys.OperatingHoursKey(clinicId),
            [ClinicCacheKeys.AllTag],
            (scopeFactory, clinicId),
            static async (state, token) =>
            {
                // Own scope: the factory is shared by concurrent callers and outlives this request's DbContext.
                await using AsyncServiceScope scope = state.scopeFactory.CreateAsyncScope();
                return await LoadHoursAsync(
                    scope.ServiceProvider.GetRequiredService<IPatientBookingDbContext>(),
                    state.clinicId,
                    token
                );
            },
            ct
        );

        if (hours is null)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        return new Success<IReadOnlyList<GetClinicOperatingHoursDto>>(hours);
    }

    // Null when the clinic does not exist or is soft-deleted.
    private static async ValueTask<List<GetClinicOperatingHoursDto>?> LoadHoursAsync(
        IPatientBookingDbContext db,
        int clinicId,
        CancellationToken ct
    )
    {
        bool clinicExists = await db.Clinics.AnyAsync(c => c.Id == clinicId && c.DeletedAtUtc == null, ct);

        if (!clinicExists)
        {
            return null;
        }

        List<GetClinicOperatingHoursDto> hours = await db
            .ClinicOperatingHours
            .AsNoTracking()
            .Where(h => h.ClinicId == clinicId)
            .Select(h => new GetClinicOperatingHoursDto(h.DayOfWeek, h.OpenTime, h.CloseTime))
            .ToListAsync(ct);

        // Sort by the enum's value instead of string for proper sorting
        hours.Sort((a, b) => a.DayOfWeek.CompareTo(b.DayOfWeek));

        return hours;
    }
}
