using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Binding failures, configured link origin, and CORS; the refresh-session cap lives in RefreshTokenSessionCapEndpointTests.
[Collection(BookingEndpointCollection.Name)]
public sealed class AuthPipelineEndpointTests(BookingEndpointTestFixture fixture)
{
    private const string DeniedOrigin = "https://denied.test";

    [Fact]
    public async Task Login_MalformedJson_ReturnsValidationProblem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using StringContent content = new("{ \"email\": ", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/Auth/login", UriKind.Relative),
            content,
            ct
        );

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Login_EmptyObject_ReturnsValidationProblemNamingBothFields()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using StringContent content = new("{}", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/Auth/login", UriKind.Relative),
            content,
            ct
        );

        JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(response, HttpStatusCode.BadRequest, ct);
        Assert.Equal("validation-failed", problem.GetProperty("code").GetString());
        JsonElement errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("Email", out _));
        Assert.True(errors.TryGetProperty("Password", out _));
    }

    [Fact]
    public async Task Register_ForgedHostHeader_BuildsConfirmationLinkFromConfiguredPublicBaseUrl()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Auth/register", UriKind.Relative))
        {
            Content = JsonContent.Create(new RegisterUserDto
            {
                Email = email,
                Password = "calm river lantern meadow",
                FirstName = "Link",
                LastName = "Origin",
            }),
        };
        request.Headers.Host = "evil.test";

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        response.EnsureSuccessStatusCode();
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        EmailOutboxMessage outboxRow = await db.EmailOutboxMessages.SingleAsync(m => m.Recipient == email, ct);
        EmailEnvelope envelope = JsonSerializer.Deserialize<EmailEnvelope>(outboxRow.Payload)!;
        Assert.Contains(
            $"{BookingEndpointTestFixture.PublicBaseUrl}/api/auth/confirm-email?userId=",
            envelope.HtmlBody,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("evil.test", envelope.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetClinics_AllowedOrigin_ReturnsAllowOriginHeader()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/Clinic", UriKind.Relative));
        request.Headers.Add("Origin", BookingEndpointTestFixture.AllowedCorsOrigin);

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            BookingEndpointTestFixture.AllowedCorsOrigin,
            Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin"))
        );
    }

    [Fact]
    public async Task GetClinics_DeniedOrigin_OmitsAllowOriginHeader()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri("/api/Clinic", UriKind.Relative));
        request.Headers.Add("Origin", DeniedOrigin);

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Preflight_AllowedOrigin_IsAnsweredWithoutTokenAndAllowsMethod()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Options, new Uri("/api/Clinic", UriKind.Relative));
        request.Headers.Add("Origin", BookingEndpointTestFixture.AllowedCorsOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(
            BookingEndpointTestFixture.AllowedCorsOrigin,
            Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin"))
        );
        Assert.Contains(
            "POST",
            string.Join(',', response.Headers.GetValues("Access-Control-Allow-Methods")),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "authorization",
            string.Join(',', response.Headers.GetValues("Access-Control-Allow-Headers")),
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task Preflight_DeniedOrigin_OmitsAllowOriginHeader()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Options, new Uri("/api/Clinic", UriKind.Relative));
        request.Headers.Add("Origin", DeniedOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
