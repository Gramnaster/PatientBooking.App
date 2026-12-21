using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// NIST SP 800-63-4 policy through the real pipeline: length only, no composition rules, breach screening kept.
[Collection(BookingEndpointCollection.Name)]
public sealed class PasswordPolicyEndpointTests(BookingEndpointTestFixture fixture)
{
    [Fact]
    public async Task RegisterAsync_PasswordOneShortOfMinimum_ReturnsValidationProblemWithPolicyMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage response = await RegisterAsync(new string('a', PasswordPolicy.MinimumLength - 1), ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ValidationProblemDetails problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(ct))!;
        Assert.Contains(PasswordPolicy.TooShortMessage, problem.Errors[nameof(RegisterUserDto.Password)]);
    }

    [Fact]
    public async Task RegisterAsync_PasswordOverMaximum_ReturnsValidationProblemWithPolicyMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage response = await RegisterAsync(new string('a', PasswordPolicy.MaximumLength + 1), ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ValidationProblemDetails problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(ct))!;
        Assert.Contains(PasswordPolicy.TooLongMessage, problem.Errors[nameof(RegisterUserDto.Password)]);
    }

    [Fact]
    public async Task RegisterAsync_LowercaseOnlyMinimumLengthPassphrase_Succeeds()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage response = await RegisterAsync(new string('a', PasswordPolicy.MinimumLength), ct);

        Assert.True(response.IsSuccessStatusCode, $"Expected success but got {(int)response.StatusCode}.");
    }

    [Fact]
    public async Task RegisterAsync_BreachedPassword_StillReturnsBreachedMessage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage response = await RegisterAsync(BookingEndpointTestFixture.BreachedPassword, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        ValidationProblemDetails problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(ct))!;
        Assert.Contains(PasswordPolicy.BreachedMessage, problem.Errors[nameof(RegisterUserDto.Password)]);
    }

    private async Task<HttpResponseMessage> RegisterAsync(string password, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        RegisterUserDto dto = new()
        {
            Email = $"{Guid.NewGuid():N}@patientbooking.test",
            Password = password,
            FirstName = "Policy",
            LastName = "Test",
        };
        return await client.PostAsJsonAsync("/api/Auth/register", dto, ct);
    }
}
