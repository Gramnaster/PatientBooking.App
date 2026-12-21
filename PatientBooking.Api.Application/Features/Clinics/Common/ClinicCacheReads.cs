using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

internal static class ClinicCacheReads
{
    // A null result means "not found". It is never written to either cache, so an anonymous caller probing ids cannot fill them.
    public static async ValueTask<T?> GetOrCreateUnlessNullAsync<TState, T>(
        this HybridCache cache,
        ILogger logger,
        string key,
        string[] tags,
        TState state,
        Func<TState, CancellationToken, ValueTask<T?>> factory,
        CancellationToken ct
    ) where T : class
    {
        ArgumentNullException.ThrowIfNull(cache);

        T? result = await cache.GetOrCreateAsync(
            key,
            (state, factory),
            static async (captured, context, token) =>
            {
                T? value = await captured.factory(captured.state, token);
                if (value is null)
                {
                    context.Flags |= HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite;
                }

                return value;
            },
            tags: tags,
            cancellationToken: ct
        );

        if (result is null)
        {
            // The entry flags alone did not stop the null being stored (measured: a 404 stayed cached after the clinic returned).
            // Fail open: a cache outage must not turn a 404 into a 500.
            try
            {
                await cache.RemoveAsync(key, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.ClinicNotFoundEvictionFailed(ex.GetType().Name);
            }
        }

        return result;
    }
}
