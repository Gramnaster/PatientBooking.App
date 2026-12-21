using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// What the output cache does and does not store.
[Collection(ClinicCacheCollection.Name)]
public sealed class ClinicOutputCachePolicyTests(ClinicCacheTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetClinic_AnonymousReadThenDirectDbChange_StaysCachedWhileAuthenticatedReadBypasses()
    {
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpClient authed = await fixture.CreateAdminClientAsync(Ct);
        int clinicId = await fixture.CreateClinicAsync(Ct);
        GetClinicDto original = await ClinicCacheRequests.GetClinicAsync(anonymous, clinicId, Ct);
        string changed = $"Direct {Guid.NewGuid():N}";
        await fixture.SetClinicNameDirectAsync(clinicId, changed, Ct);
        await fixture.EvictHybridCacheAsync(Ct);

        GetClinicDto anonymousAgain = await ClinicCacheRequests.GetClinicAsync(anonymous, clinicId, Ct);
        using HttpResponseMessage authedResponse = await ClinicCacheRequests.GetAsync(authed, $"/api/Clinic/{clinicId}", Ct);

        Assert.Equal(original.Name, anonymousAgain.Name);
        Assert.Equal(HttpStatusCode.OK, authedResponse.StatusCode);
        Assert.Equal(changed, (await authedResponse.Content.ReadFromJsonAsync<GetClinicDto>(Ct))!.Name);
        Assert.Null(authedResponse.Headers.ETag);
        GetClinicDto anonymousLast = await ClinicCacheRequests.GetClinicAsync(anonymous, clinicId, Ct);
        Assert.Equal(original.Name, anonymousLast.Name);
    }

    [Fact]
    public async Task GetClinic_AuthenticatedReadFirst_IsNeverStoredInOutputCache()
    {
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpClient authed = await fixture.CreateAdminClientAsync(Ct);
        int clinicId = await fixture.CreateClinicAsync(Ct);
        _ = await ClinicCacheRequests.GetClinicAsync(authed, clinicId, Ct);
        string changed = $"Direct {Guid.NewGuid():N}";
        await fixture.SetClinicNameDirectAsync(clinicId, changed, Ct);
        await fixture.EvictHybridCacheAsync(Ct);

        GetClinicDto anonymousRead = await ClinicCacheRequests.GetClinicAsync(anonymous, clinicId, Ct);

        Assert.Equal(changed, anonymousRead.Name);
    }

    [Fact]
    public async Task GetClinic_NotFoundThenAppears_IsVisibleImmediately()
    {
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);
        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: true, Ct);
        using HttpResponseMessage missing = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);
        using HttpResponseMessage missingHours = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}/operating-hours", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingHours.StatusCode);

        await fixture.SetClinicDeletedDirectAsync(clinicId, deleted: false, Ct);
        using HttpResponseMessage probe = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);

        GetClinicDto found = await ClinicCacheRequests.GetClinicAsync(reader, clinicId, Ct);
        Assert.Equal(clinicId, found.Id);
        Assert.NotEmpty(await ClinicCacheRequests.GetHoursAsync(reader, clinicId, Ct));
    }

    [Fact]
    public async Task GetClinic_DifferentOrigins_GetSeparateEntriesWithTheirOwnCorsHeaders()
    {
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);

        using HttpResponseMessage foreign = await GetWithOriginAsync(reader, clinicId, "https://evil.test");
        using HttpResponseMessage allowed = await GetWithOriginAsync(reader, clinicId, ClinicCacheTestFixture.AllowedCorsOrigin);
        using HttpResponseMessage foreignAgain = await GetWithOriginAsync(reader, clinicId, "https://evil.test");

        Assert.False(foreign.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(
            ClinicCacheTestFixture.AllowedCorsOrigin,
            Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin"))
        );
        Assert.False(foreignAgain.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task GetClinic_TwoGzipReads_BothReturnDecodableBody()
    {
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);

        GetClinicDto firstBody = await ReadGzipClinicAsync(reader, clinicId);
        GetClinicDto secondBody = await ReadGzipClinicAsync(reader, clinicId);

        Assert.Equal(clinicId, firstBody.Id);
        Assert.Equal(firstBody, secondBody);
    }

    [Fact]
    public async Task GetClinic_GzipReadThenIdentityRead_ReturnsReadableUncompressedBody()
    {
        using HttpClient reader = fixture.CreateIsolatedClient();
        int clinicId = await fixture.CreateClinicAsync(Ct);
        GetClinicDto gzipBody = await ReadGzipClinicAsync(reader, clinicId);

        using HttpResponseMessage identity = await ClinicCacheRequests.GetAsync(reader, $"/api/Clinic/{clinicId}", Ct);

        Assert.Equal(HttpStatusCode.OK, identity.StatusCode);
        Assert.DoesNotContain("gzip", identity.Content.Headers.ContentEncoding);
        GetClinicDto identityBody = (await identity.Content.ReadFromJsonAsync<GetClinicDto>(Ct))!;
        Assert.Equal(gzipBody, identityBody);
    }

    private static async Task<GetClinicDto> ReadGzipClinicAsync(HttpClient client, int clinicId)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"/api/Clinic/{clinicId}", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
        await using Stream compressed = await response.Content.ReadAsStreamAsync(Ct);
        await using GZipStream gzip = new(compressed, CompressionMode.Decompress);
        return (await JsonSerializer.DeserializeAsync<GetClinicDto>(gzip, JsonSerializerOptions.Web, Ct))!;
    }

    private static async Task<HttpResponseMessage> GetWithOriginAsync(HttpClient client, int clinicId, string origin)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"/api/Clinic/{clinicId}", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Origin", origin);
        HttpResponseMessage response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }
}
