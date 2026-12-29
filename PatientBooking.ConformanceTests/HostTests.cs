using System.Net;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

[Collection(ConformanceCollection.Name)]
public sealed class HostTests(ConformanceFixture fixture)
{
    private static readonly string[] HttpMethods = ["get", "post", "put", "patch", "delete"];

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthProbe_RunningHost_ReturnsOk(string path)
    {
        using HttpClient client = fixture.CreateClient();

        HttpStatusCode status = await GetStatusAsync(client, path);

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task ListEmployees_Admin_ReturnsOk()
    {
        using HttpClient client = fixture.CreateClient(fixture.Actors.AdminToken);

        HttpStatusCode status = await GetStatusAsync(client, "/api/Employees");

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task GetMyBookings_Patients_ReturnOk()
    {
        using HttpClient first = fixture.CreateClient(fixture.Actors.PatientToken);
        using HttpClient second = fixture.CreateClient(fixture.Actors.OtherPatientToken);

        HttpStatusCode firstStatus = await GetStatusAsync(first, "/api/Booking");
        HttpStatusCode secondStatus = await GetStatusAsync(second, "/api/Booking");

        Assert.Equal(HttpStatusCode.OK, firstStatus);
        Assert.Equal(HttpStatusCode.OK, secondStatus);
    }

    [Fact]
    public async Task GetClinicBoard_EmployeeOfTheClinic_ReturnsOk()
    {
        using HttpClient client = fixture.CreateClient(fixture.Actors.EmployeeToken);

        // The board needs a day, and any day does for a permission check.
        HttpStatusCode status = await GetStatusAsync(
            client,
            $"/api/clinic/{fixture.Actors.ClinicId}/board?date=2030-01-07"
        );

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task OpenApiDocument_RunningHost_Has56Operations()
    {
        using HttpClient client = fixture.CreateClient();

        string json = await client.GetStringAsync(
            new Uri("/openapi/v1.json", UriKind.Relative),
            TestContext.Current.CancellationToken
        );

        using JsonDocument document = JsonDocument.Parse(json);
        int operations = document
            .RootElement
            .GetProperty("paths")
            .EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .Count(member => HttpMethods.Contains(member.Name, StringComparer.Ordinal));
        Assert.Equal(56, operations);
    }

    private static async Task<HttpStatusCode> GetStatusAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken
        );
        return response.StatusCode;
    }
}
