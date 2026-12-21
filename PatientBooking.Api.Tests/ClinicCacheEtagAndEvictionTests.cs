using System.Net;
using System.Net.Http.Json;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Validators, and eviction after each write.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicCacheEtagAndEvictionTests(ClinicCacheTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetClinic_SecondCallWithIfNoneMatch_Returns304AndWeakEtag()
    {
        int clinicId = await fixture.CreateClinicAsync(Ct);
        using HttpClient client = fixture.CreateIsolatedClient();
        using HttpResponseMessage first = await ClinicCacheRequests.GetAsync(client, $"/api/Clinic/{clinicId}", Ct);
        string etag = first.Headers.ETag!.ToString();
        using HttpRequestMessage conditional = new(HttpMethod.Get, new Uri($"/api/Clinic/{clinicId}", UriKind.Relative));
        conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);

        using HttpResponseMessage second = await client.SendAsync(conditional, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.StartsWith("W/\"", etag, StringComparison.Ordinal);
        Assert.True(first.Headers.ETag!.IsWeak);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task UpdateClinic_AfterCachedRead_ChangesEtagAndEvictsDetailAndList()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);
        using HttpResponseMessage before = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);
        List<GetClinicDto> listBefore = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        UpdateClinicDto body = new() { Name = $"Renamed {Guid.NewGuid():N}", Address = "9 Evicted Road" };

        using HttpResponseMessage update = await admin.PutAsJsonAsync($"/api/Clinic/{clinicId}", body, Ct);

        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        using HttpResponseMessage after = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);
        GetClinicDto detail = (await after.Content.ReadFromJsonAsync<GetClinicDto>(Ct))!;
        Assert.Equal(body.Name, detail.Name);
        Assert.NotEqual(before.Headers.ETag!.ToString(), after.Headers.ETag!.ToString());
        Assert.DoesNotContain(listBefore, c => string.Equals(c.Name, body.Name, StringComparison.Ordinal));
        List<GetClinicDto> listAfter = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        Assert.Contains(listAfter, c => c.Id == clinicId && string.Equals(c.Name, body.Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateClinic_AfterCachedList_EvictsList()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        using HttpClient reader = fixture.CreateIsolatedClient();
        _ = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        CreateClinicDto body = new() { Name = $"Created {Guid.NewGuid():N}", Address = "1 Fresh Way" };

        using HttpResponseMessage create = await admin.PostAsJsonAsync("/api/Clinic", body, Ct);

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        GetClinicDto created = (await create.Content.ReadFromJsonAsync<GetClinicDto>(Ct))!;
        List<GetClinicDto> listAfter = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        Assert.Contains(listAfter, c => c.Id == created.Id);
    }

    [Fact]
    public async Task DeleteClinic_AfterCachedReads_EvictsListDetailAndHours()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);
        _ = await ClinicCacheRequests.GetClinicAsync(reader, clinicId, Ct);
        _ = await ClinicCacheRequests.GetHoursAsync(reader, clinicId, Ct);
        List<GetClinicDto> listBefore = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        Assert.Contains(listBefore, c => c.Id == clinicId);

        using HttpResponseMessage delete = await admin.DeleteAsync(new Uri($"/api/Clinic/{clinicId}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using HttpResponseMessage detail = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);
        using HttpResponseMessage hours = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}/operating-hours", Ct);
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hours.StatusCode);
        List<GetClinicDto> listAfter = await ClinicCacheRequests.ListClinicsAsync(reader, Ct);
        Assert.DoesNotContain(listAfter, c => c.Id == clinicId);
    }

    [Fact]
    public async Task UpdateOperatingHours_AfterCachedRead_EvictsHours()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);
        List<GetClinicOperatingHoursDto> before = await ClinicCacheRequests.GetHoursAsync(reader, clinicId, Ct);
        List<UpdateClinicOperatingHoursDto> week = ClinicCacheRequests.WeekOpening(new TimeOnly(9, 0), new TimeOnly(17, 0));

        using HttpResponseMessage update = await admin.PutAsJsonAsync($"/api/Clinic/{clinicId}/operating-hours", week, Ct);

        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        List<GetClinicOperatingHoursDto> after = await ClinicCacheRequests.GetHoursAsync(reader, clinicId, Ct);
        Assert.All(before.Where(h => h.DayOfWeek != DayOfWeek.Sunday), h => Assert.Equal(new TimeOnly(6, 0), h.OpenTime));
        Assert.All(after.Where(h => h.DayOfWeek != DayOfWeek.Sunday), h => Assert.Equal(new TimeOnly(9, 0), h.OpenTime));
    }
}
