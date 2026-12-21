using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Clinic routes through the real pipeline: anonymous reads, Admin-only writes, RFC 9457 failures.
[Collection(BookingEndpointCollection.Name)]
public sealed class ClinicEndpointTests(BookingEndpointTestFixture fixture)
{
    public static TheoryData<string, string> AdminRoutes =>
        new()
        {
            { "POST", "/api/Clinic" },
            { "PUT", "/api/Clinic/{clinicId}" },
            { "DELETE", "/api/Clinic/{clinicId}" },
            { "PUT", "/api/Clinic/{clinicId}/operating-hours" },
        };

    [Fact]
    public async Task ListClinics_NoToken_IncludesSeededClinic()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(new Uri("/api/Clinic", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<GetClinicDto> clinics = (await response.Content.ReadFromJsonAsync<List<GetClinicDto>>(ct))!;
        Assert.Contains(clinics, c => c.Id == fixture.ClinicId);
    }

    [Fact]
    public async Task GetClinic_NoToken_ReturnsClinic()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri($"/api/Clinic/{fixture.ClinicId}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetClinicDto clinic = (await response.Content.ReadFromJsonAsync<GetClinicDto>(ct))!;
        Assert.Equal("Endpoint Test Clinic", clinic.Name);
        Assert.Equal("1 Test Way", clinic.Address);
    }

    [Fact]
    public async Task GetClinic_UnknownId_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri($"/api/Clinic/{int.MaxValue}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "clinics.not-found", ct);
    }

    [Fact]
    public async Task GetOperatingHours_NoToken_ReturnsDefaultWeekWithClosedSunday()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            new Uri($"/api/Clinic/{clinicId}/operating-hours", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement days = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        AssertWeek(days, "06:00:00", "22:00:00");
    }

    [Fact]
    public async Task CreateClinic_AdminValidBody_ReturnsCreatedClinic()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateClinicDto body = new() { Name = $"Created {Guid.NewGuid():N}", Address = "2 New Road" };

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Clinic", body, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetClinicDto created = (await response.Content.ReadFromJsonAsync<GetClinicDto>(ct))!;
        Assert.NotEqual(0, created.Id);
        Assert.Equal(body.Name, created.Name);
        Assert.Equal(body.Address, created.Address);
    }

    [Fact]
    public async Task CreateClinic_DuplicateName_ReturnsConflictProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateClinicDto body = new() { Name = $"Duplicate {Guid.NewGuid():N}", Address = "3 Same Street" };
        using HttpResponseMessage first = await admin.PostAsJsonAsync("/api/Clinic", body, ct);
        first.EnsureSuccessStatusCode();

        using HttpResponseMessage second = await admin.PostAsJsonAsync("/api/Clinic", body, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(second, HttpStatusCode.Conflict, "clinics.name-taken", ct);
    }

    [Fact]
    public async Task CreateClinic_EmptyName_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateClinicDto body = new() { Name = string.Empty, Address = "4 Blank Lane" };

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Clinic", body, ct);

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(nameof(CreateClinicDto.Name), out _));
    }

    [Fact]
    public async Task UpdateClinic_Admin_ReturnsNoContentAndPersistsDetails()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int clinicId = await fixture.CreateClinicAsync(ct);
        UpdateClinicDto body = new() { Name = $"Renamed {Guid.NewGuid():N}", Address = "5 Updated Avenue" };

        using HttpResponseMessage response = await admin.PutAsJsonAsync($"/api/Clinic/{clinicId}", body, ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        GetClinicDto stored = (await admin.GetFromJsonAsync<GetClinicDto>($"/api/Clinic/{clinicId}", ct))!;
        Assert.Equal(body.Name, stored.Name);
        Assert.Equal(body.Address, stored.Address);
    }

    [Fact]
    public async Task UpdateClinic_UnknownId_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        UpdateClinicDto body = new() { Name = $"Ghost {Guid.NewGuid():N}", Address = "6 Nowhere" };

        using HttpResponseMessage response = await admin.PutAsJsonAsync($"/api/Clinic/{int.MaxValue}", body, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "clinics.not-found", ct);
    }

    [Fact]
    public async Task DeleteClinic_Admin_ReturnsNoContentAndHidesClinic()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int clinicId = await fixture.CreateClinicAsync(ct);

        using HttpResponseMessage response = await admin.DeleteAsync(
            new Uri($"/api/Clinic/{clinicId}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using HttpResponseMessage afterDelete = await admin.GetAsync(
            new Uri($"/api/Clinic/{clinicId}", UriKind.Relative),
            ct
        );
        await ProblemDetailsAssertions.AssertProblemAsync(
            afterDelete,
            HttpStatusCode.NotFound,
            "clinics.not-found",
            ct
        );
    }

    [Fact]
    public async Task UpdateOperatingHours_FullWeek_ReturnsNoContentAndPersistsWindow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int clinicId = await fixture.CreateClinicAsync(ct);
        var week = Enum
            .GetValues<DayOfWeek>()
            .Select(
                day =>
                    new
                    {
                        DayOfWeek = day.ToString(),
                        OpenTime = day == DayOfWeek.Sunday ? null : "09:00:00",
                        CloseTime = day == DayOfWeek.Sunday ? null : "17:00:00",
                    }
            )
            .ToList();

        using HttpResponseMessage response = await admin.PutAsJsonAsync(
            $"/api/Clinic/{clinicId}/operating-hours",
            week,
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        JsonElement stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Clinic/{clinicId}/operating-hours", ct);
        AssertWeek(stored, "09:00:00", "17:00:00");
    }

    [Fact]
    public async Task UpdateOperatingHours_IncompleteWeek_ReturnsBadRequestProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        int clinicId = await fixture.CreateClinicAsync(ct);
        var oneDay = new[] { new { DayOfWeek = "Monday", OpenTime = "09:00:00", CloseTime = "17:00:00" } };

        using HttpResponseMessage response = await admin.PutAsJsonAsync(
            $"/api/Clinic/{clinicId}/operating-hours",
            oneDay,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "clinics.operating-hours-incomplete-week",
            ct
        );
    }

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    public async Task AdminRoute_NoToken_ReturnsUnauthorizedProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await SendAsync(client, method, path, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Unauthorized, ct);
    }

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    public async Task AdminRoute_PatientToken_ReturnsForbiddenProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Plain", "Patient", ct);
        using HttpClient patient = client;

        using HttpResponseMessage response = await SendAsync(patient, method, path, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Theory]
    [MemberData(nameof(AdminRoutes))]
    public async Task AdminRoute_EmployeeToken_ReturnsForbiddenProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;

        using HttpResponseMessage response = await SendAsync(employee, method, path, ct, clinicId);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    // {clinicId} always points at a throwaway clinic, never the shared fixture clinic.
    private async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string method,
        string path,
        CancellationToken ct,
        int? clinicId = null
    )
    {
        int target = clinicId ?? await fixture.CreateClinicAsync(ct);
        string resolved = path.Replace(
            "{clinicId}",
            target.ToString(CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(resolved, UriKind.Relative));
        return await client.SendAsync(request, ct);
    }

    // Seven distinct weekdays; Sunday is closed and every other day uses the given window.
    private static void AssertWeek(JsonElement days, string open, string close)
    {
        Dictionary<string, JsonElement> byDay = days.EnumerateArray().ToDictionary(
            d => d.GetProperty("dayOfWeek").GetString()!,
            d => d,
            StringComparer.Ordinal
        );
        Assert.Equal(7, byDay.Count);
        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            JsonElement entry = byDay[day.ToString()];
            if (day == DayOfWeek.Sunday)
            {
                Assert.Equal(JsonValueKind.Null, entry.GetProperty("openTime").ValueKind);
                Assert.Equal(JsonValueKind.Null, entry.GetProperty("closeTime").ValueKind);
            }
            else
            {
                Assert.Equal(open, entry.GetProperty("openTime").GetString());
                Assert.Equal(close, entry.GetProperty("closeTime").GetString());
            }
        }
    }
}
