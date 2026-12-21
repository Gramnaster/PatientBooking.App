using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Hybrid;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Application.Features.Clinics.Common;

namespace PatientBooking.Api.Caching;

// Evicts the clinic catalog from both caches by the shared tag. The write already committed, so each eviction is best-effort.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via AddSingleton<IClinicCacheInvalidator, ClinicCacheInvalidator>.")]
internal sealed class ClinicCacheInvalidator(
    HybridCache hybridCache,
    IOutputCacheStore outputCacheStore,
    ILogger<ClinicCacheInvalidator> logger
) : IClinicCacheInvalidator
{
    private static readonly TimeSpan EvictionTimeout = TimeSpan.FromSeconds(2);

    public async ValueTask InvalidateAsync(int clinicId)
    {
        // Not the request token: a client disconnect after the commit must not leave stale entries behind.
        using CancellationTokenSource timeout = new(EvictionTimeout);
        CancellationToken ct = timeout.Token;

        // Hybrid first: an output-cache miss in between must not refill from a stale hybrid entry.
        await TryEvictAsync(() => hybridCache.RemoveByTagAsync(ClinicCacheKeys.AllTag, ct), "hybrid-cache", clinicId);
        await TryEvictAsync(
            () => outputCacheStore.EvictByTagAsync(ClinicCacheKeys.AllTag, ct),
            "output-cache",
            clinicId
        );
    }

    // Boundary after a committed write: log and continue, never roll back or mask it. Stale reads end at the entry TTL.
    private async ValueTask TryEvictAsync(Func<ValueTask> evict, string cache, int clinicId)
    {
#pragma warning disable CA1031 // Boundary after a committed write: log and continue; stale reads end at the entry TTL.
        try
        {
            await evict();
        }
        // cwm:ignore AP005 Must also catch the 2 s timeout cancellation, so no OperationCanceledException filter.
        catch (Exception ex)
        {
            logger.ClinicEvictionFailed(ex, cache, clinicId);
        }
#pragma warning restore CA1031
    }
}
