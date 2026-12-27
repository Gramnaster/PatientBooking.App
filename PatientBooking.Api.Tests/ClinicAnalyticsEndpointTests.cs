using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// The analytics read endpoint over seeded metrics rows. The projector that fills them has its own tests.
[Collection(BookingEndpointCollection.Name)]
public sealed class ClinicAnalyticsEndpointTests(BookingEndpointTestFixture fixture)
{
    private static readonly DateOnly First = new(2026, 3, 1);
    private static readonly DateOnly Last = new(2026, 3, 31);
    private static readonly DateTimeOffset Updated = new(2026, 3, 31, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetClinicAnalytics_AssignedEmployee_ReturnsInclusiveDaysAndWeightedTotals()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        await SeedAsync(
            [
                Day(clinicId, First.AddDays(-1), waitSeconds: 999, samples: 1),
                Day(clinicId, Last, waitSeconds: 900, samples: 3),
                Day(clinicId, First, waitSeconds: 100, samples: 1),
                Day(clinicId, First.AddDays(5), waitSeconds: 0, samples: 0),
                Day(clinicId, Last.AddDays(1), waitSeconds: 999, samples: 1),
                Day(otherClinicId, First, waitSeconds: 999, samples: 1),
            ],
            ct
        );
        (HttpClient staffClient, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = staffClient;

        using HttpResponseMessage response = await employee.GetAsync(RangeUri(clinicId, First, Last), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        ClinicAnalyticsDto body = (await response.Content.ReadFromJsonAsync<ClinicAnalyticsDto>(ct))!;
        Assert.Equal((clinicId, First, Last), (body.ClinicId, body.From, body.To));
        Assert.Equal(
            (15, 12, 9, 6, 3),
            (body.CreatedCount, body.CheckedInCount, body.CompletedCount, body.CancelledCount, body.NoShowCount)
        );
        Assert.Equal(286.50m, body.ConfirmedRevenue);
        // 1000 seconds over 4 consultations. The mean of the daily averages would be 200.
        Assert.Equal(250, body.AverageWaitSeconds);
        Assert.Equal([First, First.AddDays(5), Last], body.Days.Select(day => day.Date));
        Assert.Equal([100, null, 300], body.Days.Select(day => day.AverageWaitSeconds));
        Assert.Equal(new ClinicAnalyticsDayDto(Last, 5, 4, 3, 2, 1, 300, 95.50m, Updated), body.Days[^1]);
    }

    [Fact]
    public async Task GetClinicAnalytics_NoMetrics_ReturnsZeroTotalsAndNullWait()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);

        JsonElement body = await admin.GetFromJsonAsync<JsonElement>(RangeUri(clinicId, First, First), ct);

        Assert.Equal(0, body.GetProperty("createdCount").GetInt32());
        Assert.Equal(0m, body.GetProperty("confirmedRevenue").GetDecimal());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("averageWaitSeconds").ValueKind);
        Assert.Empty(body.GetProperty("days").EnumerateArray());
    }

    [Fact]
    public async Task GetClinicAnalytics_CallerAndClinicVariants_EnforcesAccess()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient staffClient, _) = await fixture.CreateEmployeeClientAsync(otherClinicId, ct);
        using HttpClient otherEmployee = staffClient;
        (HttpClient patientClient, _) = await fixture.CreatePatientClientAsync("Analytics", "Outsider", ct);
        using HttpClient patient = patientClient;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        using HttpClient anonymous = fixture.CreateClient();
        Uri uri = RangeUri(clinicId, First, Last);

        using HttpResponseMessage unauthenticated = await anonymous.GetAsync(uri, ct);
        using HttpResponseMessage asPatient = await patient.GetAsync(uri, ct);
        using HttpResponseMessage asOtherClinic = await otherEmployee.GetAsync(uri, ct);
        using HttpResponseMessage unknownClinic = await admin.GetAsync(RangeUri(int.MaxValue, First, Last), ct);

        await ProblemDetailsAssertions.ReadProblemAsync(unauthenticated, HttpStatusCode.Unauthorized, ct);
        await ProblemDetailsAssertions.ReadProblemAsync(asPatient, HttpStatusCode.Forbidden, ct);
        await ProblemDetailsAssertions.ReadProblemAsync(asOtherClinic, HttpStatusCode.Forbidden, ct);
        await ProblemDetailsAssertions.AssertProblemAsync(
            unknownClinic,
            HttpStatusCode.NotFound,
            "clinics.not-found",
            ct
        );
    }

    [Theory]
    [InlineData("", "from")]
    [InlineData("?from=2026-03-01", "to")]
    [InlineData("?to=2026-03-01", "from")]
    [InlineData("?from=2026-03-01&to=not-a-date", "to")]
    [InlineData("?from=2026-03-02&to=2026-03-01", "to")]
    [InlineData("?from=2026-01-01&to=2027-01-02", "to")]
    public async Task GetClinicAnalytics_InvalidRange_ReturnsValidationProblem(string query, string field)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);

        using HttpResponseMessage response = await admin.GetAsync(
            new Uri($"/api/clinic/{fixture.ClinicId}/analytics{query}", UriKind.Relative),
            ct
        );

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task GetClinicAnalytics_LongestRange_IsAccepted()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        DateOnly start = new(2026, 1, 1);

        // 366 days with both ends counted.
        using HttpResponseMessage response = await admin.GetAsync(
            RangeUri(fixture.ClinicId, start, start.AddDays(365)),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static ClinicDailyMetrics Day(int clinicId, DateOnly date, long waitSeconds, int samples) =>
        new()
        {
            ClinicId = clinicId,
            DateUtc = date,
            CreatedCount = 5,
            CheckedInCount = 4,
            CompletedCount = 3,
            CancelledCount = 2,
            NoShowCount = 1,
            TotalWaitSeconds = waitSeconds,
            WaitSampleCount = samples,
            ConfirmedRevenue = 95.50m,
            UpdatedAtUtc = Updated,
        };

    private async Task SeedAsync(ClinicDailyMetrics[] days, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        db.AddRange(days);
        await db.SaveChangesAsync(ct);
    }

    private static Uri RangeUri(int clinicId, DateOnly from, DateOnly to) =>
        new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"/api/clinic/{clinicId}/analytics?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"
            ),
            UriKind.Relative
        );
}
