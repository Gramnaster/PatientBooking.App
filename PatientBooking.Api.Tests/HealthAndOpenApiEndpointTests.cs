using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Probes and the OpenAPI document are public, so every request is anonymous.
[Collection(BookingEndpointCollection.Name)]
public sealed class HealthAndOpenApiEndpointTests(BookingEndpointTestFixture fixture)
{
    [Fact]
    public async Task GetLive_NoToken_ReturnsHealthy()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task GetReady_NoToken_ReportsHealthyDatabase()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
        Assert.Equal("Healthy", body.GetProperty("checks").GetProperty("database").GetString());
    }

    [Fact]
    public async Task GetOpenApiDocument_NoToken_ReturnsVersion32()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement document = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("3.2.0", document.GetProperty("openapi").GetString());
    }

    [Fact]
    public async Task GetOpenApiDocument_NoToken_DescribesFortyFiveOperations()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement document = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        string[] httpMethods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];
        int operations = document
            .GetProperty("paths")
            .EnumerateObject()
            .Sum(
                path => path
                    .Value
                    .EnumerateObject()
                    .Count(item => httpMethods.Contains(item.Name, StringComparer.Ordinal))
            );
        Assert.Equal(45, operations);
    }

    [Fact]
    public async Task GetOpenApiDocument_AcceptsZstd_RespondsWithZstdEncoding()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        // WebApplicationFactory clients never decompress automatically, so the encoding header stays visible.
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/openapi/v1.json", UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("zstd");

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("zstd", response.Content.Headers.ContentEncoding, StringComparer.Ordinal);
    }
}
