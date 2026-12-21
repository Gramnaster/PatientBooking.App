using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using PatientBooking.Api.Application.Features.Clinics.Common;

namespace PatientBooking.Api.Caching;

// Output caching for the three anonymous clinic GET routes only (applied with .CacheOutput on each).
// Stores 200 responses for a short time, tagged for eviction after a clinic write, and ignores authenticated callers.
internal sealed class ClinicCatalogOutputCachePolicy : IOutputCachePolicy
{
    public const string Name = "ClinicCatalog";

    public static readonly ClinicCatalogOutputCachePolicy Instance = new();

    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private ClinicCatalogOutputCachePolicy()
    { }

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        HttpRequest request = context.HttpContext.Request;

        // An Authorization header means a per-caller response: it neither reads nor writes the shared cache.
        bool eligible = (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
            !request.Headers.ContainsKey(HeaderNames.Authorization);
        if (!eligible)
        {
            context.EnableOutputCaching = false;
            return ValueTask.CompletedTask;
        }

        context.EnableOutputCaching = true;
        context.AllowCacheLookup = true;
        context.AllowCacheStorage = true;
        // No output-cache locking: waiters share the first request's execution, so its abort would fail them all with 500. HybridCache already serializes the database read.
        context.AllowLocking = false;
        context.ResponseExpirationTimeSpan = Lifetime;

        // These routes take no query parameters, so one entry per path (a random query string cannot fan out entries).
        context.CacheVaryByRules.QueryKeys = StringValues.Empty;

        // CORS headers depend on Origin, so a response for one origin is never replayed to another.
        context.CacheVaryByRules.HeaderNames = HeaderNames.Origin;

        // One shared tag: per-id tags would let probes of nonexistent ids pile up tag metadata.
        context.Tags.Add(ClinicCacheKeys.AllTag);

        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) =>
        ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        // Only a plain 200 is stored: ProblemDetails (400/404) and anything setting a cookie are not.
        HttpResponse response = context.HttpContext.Response;
        context.AllowCacheStorage = response.StatusCode == StatusCodes.Status200OK &&
            !response.Headers.ContainsKey(HeaderNames.SetCookie);

        return ValueTask.CompletedTask;
    }
}
