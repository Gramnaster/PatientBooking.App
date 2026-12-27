using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// A not-found read must write nothing. HybridCache fills L2 after it answers, so removing the entry afterwards can lose that race.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicNotFoundCachingTests(ClinicCacheTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetClinic_NotFoundThenAppears_FirstCacheWriteIsTheFoundClinic()
    {
        RecordingDistributedCache store = new();
        await using ServiceProvider caching = CreateCaching(store);
        GetClinicHandler handler = ActivatorUtilities.CreateInstance<GetClinicHandler>(
            fixture.Services,
            caching.GetRequiredService<HybridCache>()
        );
        int clinicId = await fixture.CreateClinicAsync(Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: true, Ct);

        Outcome<GetClinicDto> missing = await handler.HandleAsync(clinicId, Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: false, Ct);
        Outcome<GetClinicDto> found = await handler.HandleAsync(clinicId, Ct);

        Assert.True(missing is AppError);
        Assert.True(found is Success<GetClinicDto>);
        Assert.Contains("\"Name\"", await store.ReadNextWriteAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetOperatingHours_NotFoundThenAppears_FirstCacheWriteIsTheFoundHours()
    {
        RecordingDistributedCache store = new();
        await using ServiceProvider caching = CreateCaching(store);
        GetOperatingHoursHandler handler = ActivatorUtilities.CreateInstance<GetOperatingHoursHandler>(
            fixture.Services,
            caching.GetRequiredService<HybridCache>()
        );
        int clinicId = await fixture.CreateClinicAsync(Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: true, Ct);

        Outcome<IReadOnlyList<GetClinicOperatingHoursDto>> missing = await handler.HandleAsync(clinicId, Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: false, Ct);
        Outcome<IReadOnlyList<GetClinicOperatingHoursDto>> found = await handler.HandleAsync(clinicId, Ct);

        Assert.True(missing is AppError);
        Assert.True(found is Success<IReadOnlyList<GetClinicOperatingHoursDto>>);
        Assert.Contains("\"DayOfWeek\"", await store.ReadNextWriteAsync(Ct), StringComparison.Ordinal);
    }

    private static ServiceProvider CreateCaching(RecordingDistributedCache store)
    {
        ServiceCollection services = new();
        services.AddSingleton<IDistributedCache>(store);
        services.AddHybridCache();
        return services.BuildServiceProvider();
    }
}
