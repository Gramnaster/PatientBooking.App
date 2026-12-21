using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// AdminOrEmployeeAuthorizationHandler end to end, with each test seeding its own clinics.
[Collection(BookingEndpointCollection.Name)]
public sealed class ClinicBookingEndpointTests(BookingEndpointTestFixture fixture)
{
    // The server writes enums as strings, so the client must read them the same way.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static TheoryData<string, string> ClinicBookingRoutes =>
        new()
        {
            { "GET", "/api/clinic/{clinicId}/booking" },
            { "POST", "/api/clinic/{clinicId}/booking" },
            { "GET", "/api/clinic/{clinicId}/booking/1" },
            { "DELETE", "/api/clinic/{clinicId}/booking/1" },
        };

    [Fact]
    public async Task GetClinicBookings_EmployeeOwnClinic_ReturnsOnlyThatClinicsBookings()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicA, ct);
        using HttpClient employee = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto first = await CreateBookingAsync(employee, clinicA, FutureMonday(), ct);
        GetBookingDto second = await CreateBookingAsync(employee, clinicA, FutureMonday().AddMinutes(30), ct);
        GetBookingDto otherClinic = await CreateBookingAsync(admin, clinicB, FutureMonday(), ct);

        using HttpResponseMessage response = await employee.GetAsync(
            new Uri($"/api/clinic/{clinicA}/booking", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<GetBookingDto> listed = (await response.Content.ReadFromJsonAsync<List<GetBookingDto>>(JsonOptions, ct))!;
        Assert.Equal(new[] { first.Id, second.Id }.Order(), listed.Select(b => b.Id).Order());
        Assert.DoesNotContain(listed, b => b.Id == otherClinic.Id);
    }

    [Fact]
    public async Task GetClinicBookings_AdminEachClinic_ReturnsOnlyThatClinicsBookings()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto inA = await CreateBookingAsync(admin, clinicA, FutureMonday(), ct);
        GetBookingDto inB = await CreateBookingAsync(admin, clinicB, FutureMonday(), ct);

        using HttpResponseMessage listA = await admin.GetAsync(
            new Uri($"/api/clinic/{clinicA}/booking", UriKind.Relative),
            ct
        );
        using HttpResponseMessage listB = await admin.GetAsync(
            new Uri($"/api/clinic/{clinicB}/booking", UriKind.Relative),
            ct
        );

        List<GetBookingDto> bookingsA = (await listA.Content.ReadFromJsonAsync<List<GetBookingDto>>(JsonOptions, ct))!;
        List<GetBookingDto> bookingsB = (await listB.Content.ReadFromJsonAsync<List<GetBookingDto>>(JsonOptions, ct))!;
        Assert.Equal(inA.Id, Assert.Single(bookingsA).Id);
        Assert.Equal(inB.Id, Assert.Single(bookingsB).Id);
    }

    [Fact]
    public async Task GetClinicBookings_EmployeeUnassignedClinic_ReturnsForbiddenProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int ownClinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(ownClinicId, ct);
        using HttpClient employee = client;

        using HttpResponseMessage response = await employee.GetAsync(
            new Uri($"/api/clinic/{fixture.ClinicId}/booking", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Fact]
    public async Task GetClinicBookings_EmployeeProfileSoftDeleted_ReturnsForbiddenProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, int employeeId) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        // Only the profile is soft-deleted, so the JWT still validates and the authorization handler decides.
        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            await db
                .Employees
                .Where(e => e.Id == employeeId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.DeletedAtUtc, DateTimeOffset.UtcNow), ct);
        }

        using HttpResponseMessage response = await employee.GetAsync(
            new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Fact]
    public async Task GetClinicBookings_EmployeeDeletedThroughAdminApi_ReturnsUnauthorizedProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, int employeeId) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        using HttpResponseMessage deleteResponse = await admin.DeleteAsync(
            new Uri($"/api/Employees/{employeeId}", UriKind.Relative),
            ct
        );
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using HttpResponseMessage response = await employee.GetAsync(
            new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative),
            ct
        );

        // The API delete also soft-deletes the account, so JwtBearer rejects the still-unexpired token first.
        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Unauthorized, ct);
    }

    [Theory]
    [MemberData(nameof(ClinicBookingRoutes))]
    public async Task ClinicBookingRoute_NoToken_ReturnsUnauthorizedProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(
            new HttpMethod(method),
            new Uri(
                path.Replace(
                    "{clinicId}",
                    fixture.ClinicId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    StringComparison.Ordinal
                ),
                UriKind.Relative
            )
        );

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Unauthorized, ct);
    }

    [Fact]
    public async Task GetClinicBookings_PatientToken_ReturnsForbiddenProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Plain", "Patient", ct);
        using HttpClient patient = client;

        using HttpResponseMessage response = await patient.GetAsync(
            new Uri($"/api/clinic/{fixture.ClinicId}/booking", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Fact]
    public async Task CreateClinicBooking_EmployeeOwnClinic_ReturnsBookingForPatient()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        int patientId = await fixture.CreatePatientProfileAsync(ct);

        using HttpResponseMessage response = await PostBookingAsync(employee, clinicId, patientId, FutureMonday(), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetBookingDto booking = (await response.Content.ReadFromJsonAsync<GetBookingDto>(JsonOptions, ct))!;
        Assert.Equal(patientId, booking.PatientId);
        Assert.NotEqual(0, booking.Id);
        using HttpResponseMessage fetched = await employee.GetAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{booking.Id}", UriKind.Relative),
            ct
        );
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
    }

    [Fact]
    public async Task CreateClinicBooking_EmployeeUnassignedClinic_ReturnsForbiddenProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int ownClinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(ownClinicId, ct);
        using HttpClient employee = client;
        int patientId = await fixture.CreatePatientProfileAsync(ct);

        using HttpResponseMessage response = await PostBookingAsync(
            employee,
            fixture.ClinicId,
            patientId,
            FutureMonday(),
            ct
        );

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Fact]
    public async Task CreateClinicBooking_UnknownPatient_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;

        using HttpResponseMessage response = await PostBookingAsync(
            employee,
            clinicId,
            int.MaxValue,
            FutureMonday(),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.NotFound,
            "bookings.patient-not-found",
            ct
        );
    }

    [Fact]
    public async Task CreateClinicBooking_MissingIdempotencyKey_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        using HttpRequestMessage request = new(
            HttpMethod.Post,
            new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative)
        )
        {
            Content = JsonContent.Create(new CreateBookingForPatientDto
            {
                PatientId = patientId,
                AppointmentStartUtc = FutureMonday()
            }),
        };

        using HttpResponseMessage response = await employee.SendAsync(request, ct);

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
    }

    [Fact]
    public async Task CreateClinicBooking_AppointmentInPast_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        int patientId = await fixture.CreatePatientProfileAsync(ct);

        using HttpResponseMessage response = await PostBookingAsync(
            employee,
            clinicId,
            patientId,
            FutureMonday().AddYears(-1),
            ct
        );

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(
            problem.GetProperty("errors").TryGetProperty(nameof(CreateBookingForPatientDto.AppointmentStartUtc), out _)
        );
    }

    [Fact]
    public async Task CancelClinicBooking_EmployeeOwnClinic_ReturnsNoContentAndRemovesBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        GetBookingDto booking = await CreateBookingAsync(employee, clinicId, FutureMonday(), ct);

        using HttpResponseMessage response = await employee.DeleteAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{booking.Id}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using HttpResponseMessage afterCancel = await employee.GetAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{booking.Id}", UriKind.Relative),
            ct
        );
        await ProblemDetailsAssertions.AssertProblemAsync(
            afterCancel,
            HttpStatusCode.NotFound,
            "bookings.not-found",
            ct
        );
    }

    [Fact]
    public async Task CancelClinicBooking_EmployeeUnassignedClinic_ReturnsForbiddenAndKeepsBooking()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        GetBookingDto booking = await CreateBookingAsync(employee, clinicId, FutureMonday(), ct);

        using HttpResponseMessage response = await employee.DeleteAsync(
            new Uri($"/api/clinic/{fixture.ClinicId}/booking/{booking.Id}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
        Assert.Null(await CancelledAtAsync(booking.Id, ct));
    }

    [Fact]
    public async Task GetClinicBooking_BookingOfAnotherClinic_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicA, ct);
        using HttpClient employeeA = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto bookingB = await CreateBookingAsync(admin, clinicB, FutureMonday(), ct);

        using HttpResponseMessage response = await employeeA.GetAsync(
            new Uri($"/api/clinic/{clinicA}/booking/{bookingB.Id}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "bookings.not-found", ct);
    }

    [Fact]
    public async Task CancelClinicBooking_BookingOfAnotherClinic_ReturnsNotFoundAndKeepsBookingActive()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicA = await fixture.CreateClinicAsync(ct);
        int clinicB = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicA, ct);
        using HttpClient employeeA = client;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetBookingDto bookingB = await CreateBookingAsync(admin, clinicB, FutureMonday(), ct);

        using HttpResponseMessage response = await employeeA.DeleteAsync(
            new Uri($"/api/clinic/{clinicA}/booking/{bookingB.Id}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "bookings.not-found", ct);
        Assert.Null(await CancelledAtAsync(bookingB.Id, ct));
        using HttpResponseMessage stillThere = await admin.GetAsync(
            new Uri($"/api/clinic/{clinicB}/booking/{bookingB.Id}", UriKind.Relative),
            ct
        );
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
    }

    [Fact]
    public async Task CancelClinicBooking_UnknownBooking_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;

        using HttpResponseMessage response = await employee.DeleteAsync(
            new Uri($"/api/clinic/{clinicId}/booking/{int.MaxValue}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "bookings.not-found", ct);
    }

    // A Monday inside the default 06:00 to 22:00 window, far enough out to clear the cancellation cutoff.
    private static DateTimeOffset FutureMonday()
    {
        DateTime day = TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(60);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return new DateTimeOffset(day.AddHours(10), TimeSpan.Zero);
    }

    private static async Task<HttpResponseMessage> PostBookingAsync(
        HttpClient client,
        int clinicId,
        int patientId,
        DateTimeOffset appointmentStartUtc,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(
            HttpMethod.Post,
            new Uri($"/api/clinic/{clinicId}/booking", UriKind.Relative)
        )
        {
            Content = JsonContent.Create(new CreateBookingForPatientDto
            {
                PatientId = patientId,
                AppointmentStartUtc = appointmentStartUtc
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return await client.SendAsync(request, ct);
    }

    private async Task<GetBookingDto> CreateBookingAsync(
        HttpClient staff,
        int clinicId,
        DateTimeOffset appointmentStartUtc,
        CancellationToken ct
    )
    {
        int patientId = await fixture.CreatePatientProfileAsync(ct);
        using HttpResponseMessage response = await PostBookingAsync(
            staff,
            clinicId,
            patientId,
            appointmentStartUtc,
            ct
        );
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GetBookingDto>(JsonOptions, ct))!;
    }

    // Null means the booking is still active (Cancel stamps DeletedAtUtc).
    private async Task<DateTimeOffset?> CancelledAtAsync(int bookingId, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == bookingId)
            .Select(b => b.DeletedAtUtc)
            .SingleAsync(ct);
    }
}
