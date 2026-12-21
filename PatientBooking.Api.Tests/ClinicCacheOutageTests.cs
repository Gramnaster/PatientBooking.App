using System.Net;
using System.Net.Http.Json;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Valkey down: reads fall back to the database and writes still commit.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicCacheOutageTests(ClinicCacheTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClinicReads_ValkeyUnreachable_StillReturnOk()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        using HttpClient client = fixture.CreateUnreachableCacheClient();

        GetClinicDto detail = await ClinicCacheRequests.GetClinicAsync(client, clinicId, Ct);
        List<GetClinicOperatingHoursDto> hours = await ClinicCacheRequests.GetHoursAsync(client, clinicId, Ct);
        List<GetClinicDto> list = await ClinicCacheRequests.ListClinicsAsync(client, Ct);

        Assert.Equal(clinicId, detail.Id);
        Assert.Equal(7, hours.Count);
        Assert.Contains(list, c => c.Id == clinicId);
    }

    [Fact]
    public async Task ClinicRead_ValkeyUnreachable_SoftDeletedClinicStill404()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: true, Ct);
        using HttpClient client = fixture.CreateUnreachableCacheClient();

        using HttpResponseMessage detail = await ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}", Ct);
        using HttpResponseMessage hours = await ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}/operating-hours", Ct);

        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hours.StatusCode);
    }

    [Fact]
    public async Task ClinicWrites_ValkeyUnreachable_StillSucceed()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        using HttpClient client = fixture.CreateUnreachableCacheClient();
        client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        CreateClinicDto body = new() { Name = $"Outage {Guid.NewGuid():N}", Address = "1 Offline Lane" };

        using HttpResponseMessage create = await client.PostAsJsonAsync("/api/Clinic", body, Ct);
        GetClinicDto created = (await create.Content.ReadFromJsonAsync<GetClinicDto>(Ct))!;
        using HttpResponseMessage update = await client.PutAsJsonAsync(
            $"/api/Clinic/{created.Id}",
            new UpdateClinicDto { Name = $"Outage renamed {Guid.NewGuid():N}", Address = "2 Offline Lane" },
            Ct
        );
        using HttpResponseMessage hours = await client.PutAsJsonAsync(
            $"/api/Clinic/{created.Id}/operating-hours",
            ClinicCacheRequests.WeekOpening(new TimeOnly(8, 0), new TimeOnly(16, 0)),
            Ct
        );

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, hours.StatusCode);
    }
}
