using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

// One real request for each error class, then the denials that cross a clinic, patient, or user boundary.
[Collection(ConformanceCollection.Name)]
public sealed class ErrorContractTests(ConformanceFixture fixture)
{
    private const string LoginPath = "/api/Auth/login";

    [Fact]
    public async Task Register_InvalidFields_ReturnsValidationProblem()
    {
        string email = NewEmail();
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/Auth/register", UriKind.Relative),
            new { email, password = "short", firstName = "", lastName = "" },
            TestContext.Current.CancellationToken
        );

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.BadRequest, "validation-failed", email);
    }

    [Fact]
    public async Task Login_MalformedJson_ReturnsValidationProblem()
    {
        string email = NewEmail();
        using HttpClient client = fixture.CreateClient();
        using StringContent content = new($$"""{"email":"{{email}}",""", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(
            new Uri(LoginPath, UriKind.Relative),
            content,
            TestContext.Current.CancellationToken
        );

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.BadRequest, "validation-failed", email);
    }

    [Fact]
    public async Task Login_WrongContentType_ReturnsUnsupportedMediaType()
    {
        string email = NewEmail();
        using HttpClient client = fixture.CreateClient();
        using StringContent content = new(email, Encoding.UTF8, "text/plain");

        using HttpResponseMessage response = await client.PostAsync(
            new Uri(LoginPath, UriKind.Relative),
            content,
            TestContext.Current.CancellationToken
        );

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.UnsupportedMediaType, code: null, email);
    }

    [Fact]
    public async Task GetMyBookings_NoToken_ReturnsUnauthorized()
    {
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/Booking");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.Unauthorized, code: null);
    }

    [Fact]
    public async Task GetMyBookings_GarbageToken_ReturnsUnauthorized()
    {
        using HttpClient client = fixture.CreateClient("not-a-token");

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/Booking");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.Unauthorized, code: null, "not-a-token");
    }

    [Fact]
    public async Task ListEmployees_Patient_ReturnsForbidden()
    {
        string token = fixture.Actors.PatientToken;
        using HttpClient client = fixture.CreateClient(token);

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/Employees");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.Forbidden, code: null, EmailOf(token));
    }

    [Fact]
    public async Task GetBooking_UnknownId_ReturnsNotFound()
    {
        string token = fixture.Actors.PatientToken;
        using HttpClient client = fixture.CreateClient(token);

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/Booking/999999999");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.NotFound, "bookings.not-found", EmailOf(token));
    }

    [Fact]
    public async Task Request_UnknownRoute_ReturnsNotFound()
    {
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, "/api/nothing-here");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.NotFound, code: null);
    }

    [Fact]
    public async Task Clinics_WrongMethod_ReturnsMethodNotAllowed()
    {
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Patch, "/api/Clinic");

        await ProblemAssert.MatchesAsync(response, HttpStatusCode.MethodNotAllowed, code: null);
        Assert.Equal(["GET", "POST"], response.Content.Headers.Allow.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task CreateBooking_TakenSlot_ReturnsConflict()
    {
        using HttpClient owner = fixture.CreateClient(fixture.Actors.PatientToken);
        using HttpClient other = fixture.CreateClient(fixture.Actors.OtherPatientToken);
        TimeOnly time = new(11, 0);
        int bookingId = await TestBookings.CreateAsync(owner, fixture.Actors.ClinicId, time);
        try
        {
            using HttpResponseMessage response = await TestBookings.SendAsync(other, fixture.Actors.ClinicId, time);

            await ProblemAssert.MatchesAsync(
                response,
                HttpStatusCode.Conflict,
                "bookings.slot-unavailable",
                EmailOf(fixture.Actors.PatientToken),
                EmailOf(fixture.Actors.OtherPatientToken)
            );
        }
        finally
        {
            await CancelAsync(owner, bookingId);
        }
    }

    [Fact]
    public async Task ClinicBookingRoutes_BookingOfAnotherClinic_AreNotFoundAndUnchanged()
    {
        using HttpClient owner = fixture.CreateClient(fixture.Actors.PatientToken);
        using HttpClient employee = fixture.CreateClient(fixture.Actors.EmployeeToken);
        int bookingId = await TestBookings.CreateAsync(owner, fixture.Actors.OtherClinicId, new TimeOnly(13, 0));
        try
        {
            string before = await GetBodyAsync(owner, $"/api/Booking/{bookingId}");
            string route = $"/api/clinic/{fixture.Actors.ClinicId}/booking/{bookingId}";
            (HttpMethod Method, string Path)[] attempts =
            [
                (HttpMethod.Get, route),
                (HttpMethod.Delete, route),
                (HttpMethod.Post, $"{route}/check-in"),
                (HttpMethod.Post, $"{route}/start"),
                (HttpMethod.Post, $"{route}/complete"),
                (HttpMethod.Post, $"{route}/no-show"),
            ];

            foreach ((HttpMethod method, string path) in attempts)
            {
                using HttpResponseMessage response = await SendAsync(employee, method, path);
                await ProblemAssert.MatchesAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "bookings.not-found",
                    EmailOf(fixture.Actors.EmployeeToken),
                    EmailOf(fixture.Actors.PatientToken)
                );
            }

            Assert.Equal(before, await GetBodyAsync(owner, $"/api/Booking/{bookingId}"));
        }
        finally
        {
            await CancelAsync(owner, bookingId);
        }
    }

    // Patients have no route that edits a booking, so reading and cancelling are the whole surface.
    [Fact]
    public async Task PatientBookingRoutes_AnotherPatient_AreNotFoundAndUnchanged()
    {
        using HttpClient owner = fixture.CreateClient(fixture.Actors.PatientToken);
        using HttpClient other = fixture.CreateClient(fixture.Actors.OtherPatientToken);
        int bookingId = await TestBookings.CreateAsync(owner, fixture.Actors.ClinicId, new TimeOnly(14, 0));
        try
        {
            string path = $"/api/Booking/{bookingId}";
            string before = await GetBodyAsync(owner, path);

            foreach (HttpMethod method in (HttpMethod[])[HttpMethod.Get, HttpMethod.Delete])
            {
                using HttpResponseMessage response = await SendAsync(other, method, path);
                await ProblemAssert.MatchesAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "bookings.not-found",
                    EmailOf(fixture.Actors.PatientToken),
                    EmailOf(fixture.Actors.OtherPatientToken)
                );
            }

            Assert.Equal(before, await GetBodyAsync(owner, path));
        }
        finally
        {
            await CancelAsync(owner, bookingId);
        }
    }

    [Fact]
    public async Task RevokeSession_AnotherUsersSession_IsNotFoundAndStillRefreshes()
    {
        SignedInPatient victim = await fixture.SignInNewPatientAsync(TestContext.Current.CancellationToken);
        using HttpClient owner = fixture.CreateClient(victim.Token);
        using HttpClient other = fixture.CreateClient(fixture.Actors.OtherPatientToken);
        using JsonDocument sessions = JsonDocument.Parse(await GetBodyAsync(owner, "/api/Auth/sessions"));
        int sessionId = Assert.Single(sessions.RootElement.EnumerateArray()).GetProperty("id").GetInt32();

        using HttpResponseMessage response = await SendAsync(
            other,
            HttpMethod.Delete,
            $"/api/Auth/sessions/{sessionId}"
        );

        await ProblemAssert.MatchesAsync(
            response,
            HttpStatusCode.NotFound,
            "auth.session-not-found",
            victim.Email,
            EmailOf(fixture.Actors.OtherPatientToken)
        );
        using HttpClient anonymous = fixture.CreateClient();
        using HttpResponseMessage refreshed = await anonymous.PostAsJsonAsync(
            new Uri("/api/Auth/refresh", UriKind.Relative),
            new { refreshToken = victim.RefreshToken },
            TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    private static string NewEmail() => $"{Guid.NewGuid():N}@patientbooking.test";

    // The caller's address as the API knows it, read from the token it issued.
    private static string EmailOf(string token)
    {
        using JsonDocument payload = JsonDocument.Parse(Base64Url.DecodeFromChars(token.Split('.')[1]));
        return payload.RootElement.GetProperty("email").GetString()!;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path)
    {
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string> GetBodyAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await SendAsync(client, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private static async Task CancelAsync(HttpClient owner, int bookingId)
    {
        using HttpResponseMessage response = await SendAsync(owner, HttpMethod.Delete, $"/api/Booking/{bookingId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
