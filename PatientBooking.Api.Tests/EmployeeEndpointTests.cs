using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Application.Features.Employees.UpdateEmployee;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Employee management is Admin-only; each test creates its own employees.
[Collection(BookingEndpointCollection.Name)]
public sealed class EmployeeEndpointTests(BookingEndpointTestFixture fixture)
{
    private const string Password = "calm river lantern meadow";

    public static TheoryData<string, string> EmployeeRoutes =>
        new()
        {
            { "POST", "/api/Employees" },
            { "GET", "/api/Employees" },
            { "GET", "/api/Employees/1" },
            { "PUT", "/api/Employees/1" },
            { "DELETE", "/api/Employees/1" },
        };

    [Fact]
    public async Task CreateEmployee_AdminValidBody_ReturnsEmployeeWithNumber()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateEmployeeDto body = NewEmployee(fixture.ClinicId);

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Employees", body, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetEmployeeDto created = (await response.Content.ReadFromJsonAsync<GetEmployeeDto>(ct))!;
        Assert.Equal(body.Email, created.Email);
        Assert.Equal(fixture.ClinicId, created.ClinicId);
        Assert.False(string.IsNullOrEmpty(created.EmployeeNumber));
    }

    [Fact]
    public async Task CreateEmployee_UnknownClinic_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);

        using HttpResponseMessage response = await admin.PostAsJsonAsync(
            "/api/Employees",
            NewEmployee(int.MaxValue),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.NotFound,
            "employees.clinic-not-found",
            ct
        );
    }

    [Fact]
    public async Task CreateEmployee_DuplicateEmail_ReturnsBadRequestProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateEmployeeDto body = NewEmployee(fixture.ClinicId);
        using HttpResponseMessage first = await admin.PostAsJsonAsync("/api/Employees", body, ct);
        first.EnsureSuccessStatusCode();

        using HttpResponseMessage second = await admin.PostAsJsonAsync("/api/Employees", body, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            second,
            HttpStatusCode.BadRequest,
            "employees.identity-rejected",
            ct
        );
    }

    [Fact]
    public async Task CreateEmployee_InvalidEmail_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateEmployeeDto body = NewEmployee(fixture.ClinicId);
        body.Email = "not-an-email";

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Employees", body, ct);

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(nameof(CreateEmployeeDto.Email), out _));
    }

    [Fact]
    public async Task CreateEmployee_BreachedPassword_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        CreateEmployeeDto body = NewEmployee(fixture.ClinicId);
        body.Password = BookingEndpointTestFixture.BreachedPassword;

        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Employees", body, ct);

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(nameof(CreateEmployeeDto.Password), out _));
    }

    [Fact]
    public async Task GetEmployee_Admin_ReturnsEmployee()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetEmployeeDto created = await CreateEmployeeAsync(admin, fixture.ClinicId, ct);

        using HttpResponseMessage response = await admin.GetAsync(
            new Uri($"/api/Employees/{created.Id}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetEmployeeDto fetched = (await response.Content.ReadFromJsonAsync<GetEmployeeDto>(ct))!;
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(created.Email, fetched.Email);
    }

    [Fact]
    public async Task GetEmployee_UnknownId_ReturnsNotFoundProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);

        using HttpResponseMessage response = await admin.GetAsync(
            new Uri($"/api/Employees/{int.MaxValue}", UriKind.Relative),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.NotFound, "employees.not-found", ct);
    }

    [Fact]
    public async Task ListEmployees_Admin_IncludesCreatedEmployee()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetEmployeeDto created = await CreateEmployeeAsync(admin, fixture.ClinicId, ct);

        using HttpResponseMessage response = await admin.GetAsync(new Uri("/api/Employees", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<GetEmployeeDto> employees = (await response.Content.ReadFromJsonAsync<List<GetEmployeeDto>>(ct))!;
        Assert.Contains(employees, e => e.Id == created.Id);
    }

    [Fact]
    public async Task UpdateEmployee_Admin_MovesEmployeeToAnotherClinic()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetEmployeeDto created = await CreateEmployeeAsync(admin, fixture.ClinicId, ct);
        int otherClinicId = await fixture.CreateClinicAsync(ct);

        using HttpResponseMessage response = await admin.PutAsJsonAsync(
            $"/api/Employees/{created.Id}",
            new UpdateEmployeeDto { ClinicId = otherClinicId },
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        GetEmployeeDto moved = (await admin.GetFromJsonAsync<GetEmployeeDto>($"/api/Employees/{created.Id}", ct))!;
        Assert.Equal(otherClinicId, moved.ClinicId);
    }

    [Fact]
    public async Task DeleteEmployee_Admin_ReturnsNoContentAndHidesEmployee()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient admin = await fixture.CreateAdminClientAsync(ct);
        GetEmployeeDto created = await CreateEmployeeAsync(admin, fixture.ClinicId, ct);

        using HttpResponseMessage response = await admin.DeleteAsync(
            new Uri($"/api/Employees/{created.Id}", UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using HttpResponseMessage afterDelete = await admin.GetAsync(
            new Uri($"/api/Employees/{created.Id}", UriKind.Relative),
            ct
        );
        await ProblemDetailsAssertions.AssertProblemAsync(
            afterDelete,
            HttpStatusCode.NotFound,
            "employees.not-found",
            ct
        );
    }

    [Theory]
    [MemberData(nameof(EmployeeRoutes))]
    public async Task EmployeeRoute_NoToken_ReturnsUnauthorizedProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Unauthorized, ct);
    }

    [Theory]
    [MemberData(nameof(EmployeeRoutes))]
    public async Task EmployeeRoute_PatientToken_ReturnsForbiddenProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _) = await fixture.CreatePatientClientAsync("Plain", "Patient", ct);
        using HttpClient patient = client;
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using HttpResponseMessage response = await patient.SendAsync(request, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    [Theory]
    [MemberData(nameof(EmployeeRoutes))]
    public async Task EmployeeRoute_EmployeeToken_ReturnsForbiddenProblem(string method, string path)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clinicId = await fixture.CreateClinicAsync(ct);
        (HttpClient client, _) = await fixture.CreateEmployeeClientAsync(clinicId, ct);
        using HttpClient employee = client;
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using HttpResponseMessage response = await employee.SendAsync(request, ct);

        await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.Forbidden, ct);
    }

    private static CreateEmployeeDto NewEmployee(int clinicId) =>
        new()
        {
            Email = $"{Guid.NewGuid():N}@patientbooking.test",
            Password = Password,
            FirstName = "Staff",
            LastName = "Member",
            ClinicId = clinicId,
        };

    private static async Task<GetEmployeeDto> CreateEmployeeAsync(HttpClient admin, int clinicId, CancellationToken ct)
    {
        using HttpResponseMessage response = await admin.PostAsJsonAsync("/api/Employees", NewEmployee(clinicId), ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GetEmployeeDto>(ct))!;
    }
}
