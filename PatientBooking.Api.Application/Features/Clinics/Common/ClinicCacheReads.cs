using Microsoft.Extensions.Caching.Hybrid;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

internal static class ClinicCacheReads
{
    // A null result means "not found". It is never written to either cache, so an anonymous caller probing ids cannot fill them.
    public static ValueTask<T?> GetOrCreateUnlessNullAsync<TState, T>(
        this HybridCache cache,
        string key,
        string[] tags,
        TState state,
        Func<TState, CancellationToken, ValueTask<T?>> factory,
        CancellationToken ct
    ) where T : class
    {
        ArgumentNullException.ThrowIfNull(cache);

        return cache.GetOrCreateAsync(
            key,
            (state, factory),
            static async (captured, context, token) =>
            {
                T? value = await captured.factory(captured.state, token);
                if (value is null)
                {
                    // Flags starts as null, and a compound |= on null leaves it null.
                    context.Flags = (context.Flags ?? HybridCacheEntryFlags.None) | HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite;
                }

                return value;
            },
            tags: tags,
            cancellationToken: ct
        );
    }
}
