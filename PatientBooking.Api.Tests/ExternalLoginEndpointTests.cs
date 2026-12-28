using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Google sign-in issues the same session as password login, and owes the same second factor.
[Collection(BookingEndpointCollection.Name)]
public sealed class ExternalLoginEndpointTests(BookingEndpointTestFixture fixture)
{
    [Fact]
    public async Task ExternalLoginAsync_NewAccount_ReturnsTokenPair()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string email = $"{Guid.NewGuid():N}@patientbooking.test";

        LoginResponseDto login = await SignInWithGoogleAsync(Google(email), ct);

        AssertFullSession(login);
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.NotNull(await userManager.FindByEmailAsync(email));
    }

    [Fact]
    public async Task ExternalLoginAsync_ExistingAccountWithoutTwoFactor_ReturnsTokenPairWhenLinkingAndWhenLinked()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, _) = await RegisterPatientAsync(ct);
        GoogleIdentity identity = Google(email);

        LoginResponseDto linking = await SignInWithGoogleAsync(identity, ct);
        LoginResponseDto linked = await SignInWithGoogleAsync(identity, ct);

        AssertFullSession(linking);
        AssertFullSession(linked);
    }

    // Someone else may have registered the address with their own password before its owner arrives.
    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task ExternalLoginAsync_LinkingExistingAccount_KeepsPasswordOnlyWhenEmailWasConfirmed(
        bool emailConfirmed,
        HttpStatusCode expectedPasswordLogin
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
            user.EmailConfirmed = emailConfirmed;
            Assert.True((await userManager.UpdateAsync(user)).Succeeded);
        }

        LoginResponseDto login = await SignInWithGoogleAsync(Google(email), ct);
        using HttpClient client = fixture.CreateClient();
        using HttpResponseMessage passwordLogin = await client.PostAsJsonAsync(
            "/api/Auth/login",
            new { email, password = BookingEndpointTestFixture.PatientPassword },
            ct
        );

        AssertFullSession(login);
        Assert.Equal(expectedPasswordLogin, passwordLogin.StatusCode);
        (ApplicationUser stored, bool hasPassword, int logins) = await ReadUserAsync(userId);
        Assert.True(stored.EmailConfirmed);
        Assert.Equal(emailConfirmed ? "Patient" : "Owner", stored.LastName);
        Assert.Equal(emailConfirmed, hasPassword);
        Assert.Equal(1, logins);
    }

    [Fact]
    public async Task ExternalLoginAsync_TwoFactorEnabled_ReturnsPendingTokenAndNoSession()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        await EnableTwoFactorAsync(userId);
        int before = await CountRefreshTokensAsync(userId, ct);

        LoginResponseDto login = await SignInWithGoogleAsync(Google(email), ct);

        Assert.True(login.RequiresTwoFactor);
        Assert.False(string.IsNullOrEmpty(login.PendingToken));
        Assert.Null(login.Token);
        Assert.Null(login.RefreshToken);
        Assert.Equal(before, await CountRefreshTokensAsync(userId, ct));
        (_, _, int logins) = await ReadUserAsync(userId);
        Assert.Equal(0, logins);
    }

    [Fact]
    public async Task TwoFactorLoginAsync_PendingTokenFromGoogleAndValidCode_ReturnsTokenPair()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        string key = await EnableTwoFactorAsync(userId);
        LoginResponseDto challenge = await SignInWithGoogleAsync(Google(email), ct);
        Assert.NotNull(challenge.PendingToken);

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(
            challenge.PendingToken,
            AuthenticatorTotp.Compute(key),
            ct
        );

        response.EnsureSuccessStatusCode();
        AssertFullSession((await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!);
    }

    [Fact]
    public async Task TwoFactorLoginAsync_PendingTokenFromGoogleAndWrongCode_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        string key = await EnableTwoFactorAsync(userId);
        LoginResponseDto challenge = await SignInWithGoogleAsync(Google(email), ct);
        Assert.NotNull(challenge.PendingToken);
        string wrongCode = AuthenticatorTotp.Compute(key) == "000000" ? "111111" : "000000";

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(challenge.PendingToken, wrongCode, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-two-factor-code",
            ct
        );
    }

    [Fact]
    public async Task ExternalLoginAsync_DeletedAccountWithTwoFactor_ReturnsAccountDeactivatedWithoutPendingToken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        await EnableTwoFactorAsync(userId);
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
            user.DeletedAtUtc = DateTimeOffset.UtcNow;
            Assert.True((await userManager.UpdateAsync(user)).Succeeded);
        }

        using HttpResponseMessage response = await PostExternalLoginAsync(Google(email), ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Forbidden,
            "auth.account-deactivated",
            ct
        );
        string body = await response.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("pendingToken", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExternalLoginAsync_DeletedUnconfirmedAccount_IsRefusedAndUnchanged()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        await UpdateUserAsync(
            userId,
            user =>
            {
                user.EmailConfirmed = false;
                user.DeletedAtUtc = DateTimeOffset.UtcNow;
            }
        );

        using HttpResponseMessage response = await PostExternalLoginAsync(Google(email), ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Forbidden,
            "auth.account-deactivated",
            ct
        );
        (ApplicationUser stored, bool hasPassword, int logins) = await ReadUserAsync(userId);
        Assert.False(stored.EmailConfirmed);
        Assert.True(hasPassword);
        Assert.Equal(0, logins);
    }

    [Fact]
    public async Task ExternalLoginAsync_ExistingAccountAndNonGoogleAddress_IsRefusedAndNotLinked()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);

        using HttpResponseMessage response = await PostExternalLoginAsync(
            Google(email) with { HostedDomain = null },
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Forbidden,
            "auth.external-link-not-allowed",
            ct
        );
        (_, bool hasPassword, int logins) = await ReadUserAsync(userId);
        Assert.True(hasPassword);
        Assert.Equal(0, logins);
    }

    [Fact]
    public async Task ExternalLoginAsync_AlreadyLinkedUnconfirmedAccount_RemovesPassword()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterPatientAsync(ct);
        GoogleIdentity identity = Google(email);
        await SignInWithGoogleAsync(identity, ct);
        await UpdateUserAsync(userId, user => user.EmailConfirmed = false);

        LoginResponseDto login = await SignInWithGoogleAsync(identity, ct);

        AssertFullSession(login);
        (ApplicationUser stored, bool hasPassword, int logins) = await ReadUserAsync(userId);
        Assert.True(stored.EmailConfirmed);
        Assert.False(hasPassword);
        Assert.Equal(1, logins);
    }

    [Theory]
    [InlineData("owner@gmail.com", null, true, true)]
    [InlineData("owner@clinic.test", "clinic.test", true, true)]
    [InlineData("owner@clinic.test", null, true, false)]
    [InlineData("owner@notgmail.com", null, true, false)]
    [InlineData("owner@gmail.com", null, false, false)]
    public void IsEmailAuthoritative_ByAddressAndDomain_TrustsOnlyGoogleHostedMail(
        string email,
        string? hostedDomain,
        bool emailVerified,
        bool expected
    )
    {
        GoogleIdentity identity = new("subject", email, emailVerified, "Google", "Patient", hostedDomain);

        Assert.Equal(expected, identity.IsEmailAuthoritative);
    }

    private static GoogleIdentity Google(string email) =>
        new(Guid.NewGuid().ToString("N"), email, EmailVerified: true, "Google", "Owner", "patientbooking.test");

    private async Task UpdateUserAsync(string userId, Action<ApplicationUser> change)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
        change(user);
        Assert.True((await userManager.UpdateAsync(user)).Succeeded);
    }

    private async Task<(ApplicationUser User, bool HasPassword, int Logins)> ReadUserAsync(string userId)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
        return (user, await userManager.HasPasswordAsync(user), (await userManager.GetLoginsAsync(user)).Count);
    }

    private static void AssertFullSession(LoginResponseDto login)
    {
        Assert.False(login.RequiresTwoFactor);
        Assert.False(string.IsNullOrEmpty(login.Token));
        Assert.False(string.IsNullOrEmpty(login.RefreshToken));
        Assert.Null(login.PendingToken);
    }

    private async Task<(string Email, string UserId)> RegisterPatientAsync(CancellationToken ct)
    {
        (HttpClient client, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Google",
            "Patient",
            ct
        );
        client.Dispose();
        return (email, userId);
    }

    // Returns the authenticator key the second step signs codes with.
    private async Task<string> EnableTwoFactorAsync(string userId)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
        Assert.True((await userManager.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await userManager.SetTwoFactorEnabledAsync(user, enabled: true)).Succeeded);
        return (await userManager.GetAuthenticatorKeyAsync(user))!;
    }

    private async Task<int> CountRefreshTokensAsync(string userId, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.RefreshTokens.CountAsync(t => t.UserId == userId, ct);
    }

    private async Task<HttpResponseMessage> PostExternalLoginAsync(GoogleIdentity identity, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        ExternalLoginDto dto = new() { Provider = "Google", IdToken = fixture.GoogleTokens.IssueIdToken(identity) };
        return await client.PostAsJsonAsync("/api/Auth/external", dto, ct);
    }

    private async Task<LoginResponseDto> SignInWithGoogleAsync(GoogleIdentity identity, CancellationToken ct)
    {
        using HttpResponseMessage response = await PostExternalLoginAsync(identity, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
    }

    private async Task<HttpResponseMessage> PostTwoFactorLoginAsync(
        string pendingToken,
        string code,
        CancellationToken ct
    )
    {
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Auth/2fa/login", UriKind.Relative))
        {
            Content = JsonContent.Create(new TwoFactorCodeDto { Code = code }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pendingToken);
        return await client.SendAsync(request, ct);
    }
}
