using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Pins the byte shape of every RFC 9457 error body the API can produce through the real pipeline.
// traceId and retryAfterSeconds change per request, so they are removed before comparing.
[Collection(ClinicCacheCollection.Name)]
public sealed class ProblemDetailsSnapshotTests(ClinicCacheTestFixture fixture)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    private static readonly int[] OperatingHoursBody = [1];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ValidationFailed_400()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        CreateClinicDto body = new() { Name = string.Empty, Address = "4 Blank Lane" };

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Clinic", body, Ct);

        await VerifyProblemAsync(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Unauthorized_401()
    {
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await anonymous.PutAsJsonAsync(
            "/api/Clinic/1/operating-hours",
            OperatingHoursBody,
            Ct
        );

        await VerifyProblemAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Forbidden_403()
    {
        using HttpClient patient = await fixture.CreatePatientClientAsync(Ct);

        using HttpResponseMessage response = await patient.DeleteAsync(new Uri("/api/Clinic/1", UriKind.Relative), Ct);

        await VerifyProblemAsync(response, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task NotFound_404()
    {
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await anonymous.GetAsync(
            new Uri($"/api/Clinic/{int.MaxValue}", UriKind.Relative),
            Ct
        );

        await VerifyProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MethodNotAllowed_405()
    {
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpRequestMessage request = new(HttpMethod.Patch, new Uri("/api/Clinic/1", UriKind.Relative));

        using HttpResponseMessage response = await anonymous.SendAsync(request, Ct);

        await VerifyProblemAsync(response, HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Conflict_409()
    {
        using HttpClient admin = await fixture.CreateAdminClientAsync(Ct);
        CreateClinicDto body = new() { Name = "Snapshot Duplicate Clinic", Address = "3 Same Street" };
        using HttpResponseMessage first = await admin.PostAsJsonAsync("/api/Clinic", body, Ct);
        first.EnsureSuccessStatusCode();

        using HttpResponseMessage second = await admin.PostAsJsonAsync("/api/Clinic", body, Ct);

        await VerifyProblemAsync(second, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task TooManyRequests_429()
    {
        // Global limiter: 100 permits a minute per client IP, then a queue of 10. The 111th request is rejected at once.
        using HttpClient client = fixture.CreateIsolatedClient();
        using CancellationTokenSource queuedCancel = new();
        const string path = "/api/does-not-exist";
        for (int sent = 0; sent < 100; sent++)
        {
            using HttpResponseMessage permitted = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.NotFound, permitted.StatusCode);
        }

        // These wait in the queue for the next window, so they are cancelled at the end instead of awaited.
        List<Task<HttpResponseMessage>> queued =
        [
            .. Enumerable
                .Range(0, 10)
                .Select(_ => client.GetAsync(new Uri(path, UriKind.Relative), queuedCancel.Token)),
        ];
        // Ten of these fill the queue; the 11th is the only one the limiter can answer at once.
        queued.Add(client.GetAsync(new Uri(path, UriKind.Relative), queuedCancel.Token));

        try
        {
            Task<HttpResponseMessage> first = await Task.WhenAny(queued).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            using HttpResponseMessage rejected = await first;

            await VerifyProblemAsync(rejected, HttpStatusCode.TooManyRequests);
        }
        finally
        {
            await queuedCancel.CancelAsync();
            foreach (Task<HttpResponseMessage> request in queued)
            {
                try
                {
                    using HttpResponseMessage completed = await request;
                }
                catch (OperationCanceledException)
                {
                    // Expected: the queued request was cancelled.
                }
            }
        }
    }

    [Fact]
    public async Task ServiceUnavailable_503()
    {
        using HttpClient client = fixture.CreateUnreachableCacheClient();

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/auth/passkeys/login/options", UriKind.Relative),
            content: null,
            Ct
        );

        await VerifyProblemAsync(response, HttpStatusCode.ServiceUnavailable);
    }

    private static async Task VerifyProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        string raw = await response.Content.ReadAsStringAsync(Ct);
        JsonObject body = JsonNode.Parse(raw)!.AsObject();
        body.Remove("traceId");
        body.Remove("retryAfterSeconds");

        string snapshot = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)response.StatusCode} {response.StatusCode}\n{response.Content.Headers.ContentType?.MediaType}\n{body.ToJsonString(Indented)}"
        );
        GoldenFile.AssertMatches($"Problem_{(int)response.StatusCode}", snapshot);
    }
}
