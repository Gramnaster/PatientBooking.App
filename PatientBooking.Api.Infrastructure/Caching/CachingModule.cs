using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IO;
using StackExchange.Redis;

namespace PatientBooking.Api.Infrastructure.Caching;

public static class CachingModule
{
    // ConnectionStrings:cache holds the Valkey endpoint, for example "valkey:6379,password=...".
    private const string ValkeyConnectionName = "cache";

    // Short on purpose: eviction failure means stale reads until this TTL, and a lost L2 entry costs one DB read.
    private static readonly TimeSpan EntryExpiration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LocalEntryExpiration = TimeSpan.FromMinutes(1);
    private const int MaximumPayloadBytes = 256 * 1024;
    private const int MaximumKeyLength = 256;
    private const int ValkeyTimeoutMilliseconds = 500;

    public static IHostApplicationBuilder AddCaching(
        this IHostApplicationBuilder builder,
        bool isBuildTimeTooling,
        bool migrateOnly
    )
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Always registered: without an IDistributedCache it runs in-process (L1) only.
        builder.Services.AddHybridCache(options =>
        {
            options.MaximumPayloadBytes = MaximumPayloadBytes;
            options.MaximumKeyLength = MaximumKeyLength;
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = EntryExpiration,
                LocalCacheExpiration = LocalEntryExpiration,
            };
        });

        // Registration only; no consumer yet.
        builder.Services.AddSingleton(new RecyclableMemoryStreamManager());

        // Build-time OpenAPI export and --migrate must never touch Valkey, and an unset endpoint means L1 only.
        if (
            isBuildTimeTooling || migrateOnly || string.IsNullOrWhiteSpace(
                builder.Configuration.GetConnectionString(ValkeyConnectionName)
            )
        )
        {
            return builder;
        }

        // Fail-open: cache reads and writes must never take the API down, so the multiplexer connects without
        // aborting, commands fail fast while Valkey is unreachable, and HybridCache falls back to L1 and the database.
        builder.AddRedisDistributedCache(ValkeyConnectionName, configureOptions: options =>
        {
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = ValkeyTimeoutMilliseconds;
            options.SyncTimeout = ValkeyTimeoutMilliseconds;
            options.AsyncTimeout = ValkeyTimeoutMilliseconds;
            options.BacklogPolicy = BacklogPolicy.FailFast;
        });

        return builder;
    }
}
