using System.Diagnostics.CodeAnalysis;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Features.Clinics.Common;

namespace PatientBooking.Benchmarks;

// An L1-only HybridCache read of an already-cached clinic: the cost every cached clinic request pays before the output cache.
[MemoryDiagnoser]
public class HybridCacheBenchmarks
{
    private const string Key = "clinics:v1:1";

    // BenchmarkDotNet requires an unsealed class, so IDISP006 cannot be met by implementing IDisposable; GlobalCleanup disposes it.
    [SuppressMessage("Usage", "IDISP006", Justification = "Disposed in GlobalCleanup; BenchmarkDotNet needs an unsealed non-IDisposable class")]
    private readonly ServiceProvider provider = BuildProvider();

    private HybridCache cache = null!;

    // cwm:ignore AP009 BenchmarkDotNet invokes GlobalSetup with no arguments.
    [GlobalSetup]
    public async Task SetupAsync()
    {
        cache = provider.GetRequiredService<HybridCache>();
        _ = await cache.GetOrCreateAsync(
            Key,
            static _ => ValueTask.FromResult(new GetClinicDto(1, "Example Clinic", "1 Example Street"))
        );
    }

    [GlobalCleanup]
    public void Cleanup() => provider.Dispose();

    [Benchmark]
    public ValueTask<GetClinicDto> HybridCacheL1Hit() =>
        cache.GetOrCreateAsync(
            Key,
            static _ => ValueTask.FromResult(new GetClinicDto(1, "Example Clinic", "1 Example Street"))
        );

    private static ServiceProvider BuildProvider()
    {
        ServiceCollection services = new();
        services.AddHybridCache();
        return services.BuildServiceProvider();
    }
}
