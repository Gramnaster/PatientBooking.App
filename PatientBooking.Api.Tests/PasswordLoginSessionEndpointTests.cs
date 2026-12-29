using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Auth.RefreshSession;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Password login issues the same hashed, rotating refresh token as the other sign-in paths, and the JWT boundary is strict.
[Collection(BookingEndpointCollection.Name)]
public sealed class PasswordLoginSessionEndpointTests(BookingEndpointTestFixture fixture)
{
    private const string SessionsRoute = "/api/Auth/sessions";
    private const string DisableTwoFactorRoute = "/api/Auth/2fa/disable";
    private const string SetupRoute = "/api/Auth/2fa/setup";
    private const string ReplacementPassword = "a brand new long passphrase 9271";

    [Fact]
    public async Task LoginAsync_ValidPassword_IssuesRefreshTokenStoredOnlyAsHash()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Login",
            "Refresh",
            ct
        );
        registeredClient.Dispose();

        LoginResponseDto login = await LoginAsync(email, ct);

        Assert.False(string.IsNullOrEmpty(login.Token));
        Assert.False(string.IsNullOrEmpty(login.RefreshToken));
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        string rawToken = login.RefreshToken!;
        string hash = HashToken(rawToken);
        Assert.True(await db.RefreshTokens.AnyAsync(t => t.UserId == userId && t.TokenHash == hash, ct));
        Assert.False(await db.RefreshTokens.AnyAsync(t => t.TokenHash == rawToken, ct));
    }

    [Fact]
    public async Task RefreshTokenAsync_TokenFromPasswordLogin_RotatesOnceThenRejectsReuse()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Login",
            "Rotate",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto login = await LoginAsync(email, ct);
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage first = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = login.RefreshToken! },
            ct
        );
        using HttpResponseMessage replay = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = login.RefreshToken! },
            ct
        );

        first.EnsureSuccessStatusCode();
        LoginResponseDto rotated = (await first.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
        Assert.False(string.IsNullOrEmpty(rotated.RefreshToken));
        Assert.NotEqual(login.RefreshToken, rotated.RefreshToken);
        System.Text.Json.JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
            replay,
            HttpStatusCode.Forbidden,
            ct
        );
        Assert.Equal("auth.invalid-refresh-token", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task LoginAsync_WrongPassword_StillReturnsInvalidCredentialsAndIssuesNoRefreshToken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Login",
            "Wrong",
            ct
        );
        registeredClient.Dispose();
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        int before = await db.RefreshTokens.CountAsync(t => t.UserId == userId, ct);
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/login",
            new LoginUserDto { Email = email, Password = "a different long passphrase" },
            ct
        );

        System.Text.Json.JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            ct
        );
        Assert.Equal("auth.invalid-credentials", problem.GetProperty("code").GetString());
        Assert.Equal(before, await db.RefreshTokens.CountAsync(t => t.UserId == userId, ct));
    }

    [Fact]
    public async Task LoginAsync_ValidPassword_AccessTokenCarriesRawSubAndRoleClaims()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Login",
            "Claims",
            ct
        );
        registeredClient.Dispose();

        LoginResponseDto login = await LoginAsync(email, ct);

        JsonWebToken jwt = new JsonWebTokenHandler().ReadJsonWebToken(login.Token!);
        Assert.Equal(userId, jwt.GetClaim(JwtRegisteredClaimNames.Sub).Value);
        Assert.Equal("Patient", jwt.GetClaim(AuthClaimTypes.Role).Value);
        Assert.DoesNotContain(jwt.Claims, c => c.Type.StartsWith("http://", StringComparison.Ordinal));
        Assert.Equal(SecurityAlgorithms.HmacSha256, jwt.Alg);
    }

    [Fact]
    public async Task ResetPasswordAsync_ValidToken_RevokesOldRefreshTokens()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Reset",
            "Revoke",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto login = await LoginAsync(email, ct);
        string resetToken;
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByIdAsync(userId))!;
            resetToken = System
                .Buffers
                .Text
                .Base64Url
                .EncodeToString(Encoding.UTF8.GetBytes(await userManager.GeneratePasswordResetTokenAsync(user)));
        }
        using HttpClient client = fixture.CreateClient();

        using HttpResponseMessage reset = await client.PostAsJsonAsync(
            "/api/Auth/reset-password",
            new ResetPasswordDto
            {
                UserId = userId,
                Token = resetToken,
                NewPassword = "a brand new long passphrase 9271",
            },
            ct
        );
        using HttpResponseMessage refresh = await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = login.RefreshToken! },
            ct
        );

        reset.EnsureSuccessStatusCode();
        System.Text.Json.JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
            refresh,
            HttpStatusCode.Forbidden,
            ct
        );
        Assert.Equal("auth.invalid-refresh-token", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ManageInfoAsync_JwtFromPasswordLogin_ReturnsNotFoundBecauseIdentityApiIsNotMapped()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Manage",
            "Info",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto login = await LoginAsync(email, ct);
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri("/api/defaultauth/manage/info", UriKind.Relative)
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);

        using HttpResponseMessage response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        System.Text.Json.JsonElement problem = await ProblemDetailsAssertions.ReadProblemAsync(
            response,
            HttpStatusCode.NotFound,
            ct
        );
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task GetSessionsAsync_Hs256TokenSignedWithServerKey_ReturnsOk()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, _) = await fixture.CreatePatientClientWithEmailAsync(
            "Jwt",
            "Control",
            ct
        );
        registeredClient.Dispose();

        using HttpResponseMessage response = await GetSessionsAsync(
            CreateToken(userId, SecurityAlgorithms.HmacSha256),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetSessionsAsync_Hs512TokenSignedWithServerKey_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, _) = await fixture.CreatePatientClientWithEmailAsync(
            "Jwt",
            "Alg",
            ct
        );
        registeredClient.Dispose();

        using HttpResponseMessage response = await GetSessionsAsync(CreateHs512Token(userId), ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetSessionsAsync_UnsignedAlgNoneToken_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId, _) = await fixture.CreatePatientClientWithEmailAsync(
            "Jwt",
            "None",
            ct
        );
        registeredClient.Dispose();
        string header = Base64Url("""{"alg":"none","typ":"JWT"}""");

        using HttpResponseMessage response = await GetSessionsAsync($"{header}.{Base64Url(PayloadJson(userId))}.", ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LoginAsync_UnconfirmedAccountCorrectPassword_ReturnsEmailNotConfirmed()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, _) = await RegisterUnconfirmedAsync(ct);

        using HttpResponseMessage response = await PostLoginAsync(
            email,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Forbidden,
            "auth.email-not-confirmed",
            ct
        );
    }

    [Fact]
    public async Task LoginAsync_UnconfirmedAccountWrongPasswordRepeated_LocksOutAndNeverRevealsConfirmationState()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, string userId) = await RegisterUnconfirmedAsync(ct);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage wrong = await PostLoginAsync(email, "a different long passphrase", ct);
            await ProblemDetailsAssertions.AssertProblemAsync(
                wrong,
                HttpStatusCode.Unauthorized,
                "auth.invalid-credentials",
                ct
            );
        }

        using HttpResponseMessage correctWhileLocked = await PostLoginAsync(
            email,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );
        await ProblemDetailsAssertions.AssertProblemAsync(
            correctWhileLocked,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            ct
        );
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await userManager.IsLockedOutAsync((await userManager.FindByIdAsync(userId))!));
    }

    [Fact]
    public async Task LoginAsync_UnknownEmail_ReturnsSameProblemAsWrongPassword()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string knownEmail) = await fixture.CreatePatientClientWithEmailAsync(
            "Login",
            "Unknown",
            ct
        );
        registeredClient.Dispose();

        using HttpResponseMessage wrong = await PostLoginAsync(knownEmail, "a different long passphrase", ct);
        using HttpResponseMessage unknown = await PostLoginAsync(
            $"{Guid.NewGuid():N}@patientbooking.test",
            "a different long passphrase",
            ct
        );

        System.Text.Json.JsonElement wrongProblem = await ProblemDetailsAssertions.ReadProblemAsync(
            wrong,
            HttpStatusCode.Unauthorized,
            ct
        );
        System.Text.Json.JsonElement unknownProblem = await ProblemDetailsAssertions.ReadProblemAsync(
            unknown,
            HttpStatusCode.Unauthorized,
            ct
        );
        Assert.Equal("auth.invalid-credentials", unknownProblem.GetProperty("code").GetString());
        Assert.Equal(
            wrongProblem.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal),
            unknownProblem.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
        );
        Assert.Equal(wrongProblem.GetProperty("detail").GetString(), unknownProblem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task EnableTwoFactorAsync_ValidCode_RevokesRefreshTokensButKeepsCurrentAccessToken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, _, string email) = await fixture.CreatePatientClientWithEmailAsync("Two", "Enable", ct);
        using HttpClient callerClient = client;
        LoginResponseDto otherSession = await LoginAsync(email, ct);

        using HttpResponseMessage enable = await EnableTwoFactorAsync(callerClient, ct);
        using HttpResponseMessage refresh = await RefreshAsync(otherSession.RefreshToken!, ct);
        using HttpResponseMessage callerStillAuthorized = await callerClient.GetAsync(
            new Uri(SessionsRoute, UriKind.Relative),
            ct
        );

        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(
            refresh,
            HttpStatusCode.Forbidden,
            "auth.invalid-refresh-token",
            ct
        );
        Assert.Equal(HttpStatusCode.OK, callerStillAuthorized.StatusCode);
    }

    [Fact]
    public async Task DisableTwoFactorAsync_AfterEnable_RevokesRefreshTokens()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);
        string? keyBefore;
        await using (AsyncServiceScope before = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> manager = before.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            keyBefore = await manager.GetAuthenticatorKeyAsync((await manager.FindByEmailAsync(email))!);
        }

        using HttpResponseMessage disable = await PostDisableTwoFactorAsync(
            sessionClient,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );
        using HttpResponseMessage refresh = await RefreshAsync(session.RefreshToken!, ct);

        Assert.Equal(HttpStatusCode.NoContent, disable.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(
            refresh,
            HttpStatusCode.Forbidden,
            "auth.invalid-refresh-token",
            ct
        );
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
        Assert.False(await userManager.GetTwoFactorEnabledAsync(user));
        Assert.False(string.IsNullOrEmpty(keyBefore));
        Assert.NotEqual(keyBefore, await userManager.GetAuthenticatorKeyAsync(user));
    }

    [Fact]
    public async Task DisableTwoFactorAsync_WrongPassword_ReturnsInvalidCredentialsAndChangesNothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);

        using HttpResponseMessage disable = await PostDisableTwoFactorAsync(
            sessionClient,
            "a different long passphrase",
            ct
        );
        LoginResponseDto challenge = await LoginForChallengeAsync(email, ct);
        using HttpResponseMessage refresh = await RefreshAsync(session.RefreshToken!, ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            disable,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            ct
        );
        Assert.False(string.IsNullOrEmpty(challenge.PendingToken));
        Assert.True(string.IsNullOrEmpty(challenge.Token));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    // No body and no Content-Type is 415 on every required-body route (BindingFailureFilterFactory).
    public static TheoryData<string?, HttpStatusCode> InvalidDisableBodies => new()
    {
        { null, HttpStatusCode.UnsupportedMediaType },
        { string.Empty, HttpStatusCode.BadRequest },
        { "{}", HttpStatusCode.BadRequest },
        { """{"currentPassword":""}""", HttpStatusCode.BadRequest },
        { $$"""{"currentPassword":"{{new string('a', 600)}}"}""", HttpStatusCode.BadRequest },
    };

    [Theory]
    [MemberData(nameof(InvalidDisableBodies))]
    public async Task DisableTwoFactorAsync_InvalidBody_IsRejectedWithoutCountingTowardLockout(
        string? body,
        HttpStatusCode expected
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);
        using StringContent? content = body is null ? null : new(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage disable = await sessionClient.PostAsync(
            new Uri(DisableTwoFactorRoute, UriKind.Relative),
            content,
            ct
        );

        Assert.Equal(expected, disable.StatusCode);
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
        Assert.True(await userManager.GetTwoFactorEnabledAsync(user));
        Assert.Equal(0, await userManager.GetAccessFailedCountAsync(user));
    }

    [Fact]
    public async Task DisableTwoFactorAsync_WrongPasswordRepeated_CountsTowardLockout()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage wrong = await PostDisableTwoFactorAsync(
                sessionClient,
                "a different long passphrase",
                ct
            );
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        // The account is now locked, so even the correct password is refused.
        using HttpResponseMessage correct = await PostDisableTwoFactorAsync(
            sessionClient,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            correct,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            ct
        );
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
        Assert.True(await userManager.IsLockedOutAsync(user));
        Assert.True(await userManager.GetTwoFactorEnabledAsync(user));
    }

    [Fact]
    public async Task DisableTwoFactorAsync_AccountWithoutPassword_ReturnsPasswordConfirmationRequired()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
        Assert.True((await userManager.RemovePasswordAsync(user)).Succeeded);

        using HttpResponseMessage disable = await PostDisableTwoFactorAsync(
            sessionClient,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            disable,
            HttpStatusCode.BadRequest,
            "auth.password-confirmation-required",
            ct
        );
        await using AsyncServiceScope after = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> reloaded = after.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await reloaded.GetTwoFactorEnabledAsync((await reloaded.FindByEmailAsync(email))!));
    }

    [Fact]
    public async Task TwoFactorSetupAsync_TwoFactorEnabled_ReturnsConflictWithoutKeyAndKeepsKey()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);
        string keyBefore = await AuthenticatorKeyAsync(email);

        using HttpResponseMessage setup = await sessionClient.GetAsync(new Uri(SetupRoute, UriKind.Relative), ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            setup,
            HttpStatusCode.Conflict,
            "auth.two-factor-already-enabled",
            ct
        );
        string body = await setup.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain(keyBefore, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sharedKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(keyBefore, await AuthenticatorKeyAsync(email));
    }

    [Fact]
    public async Task TwoFactorSetupAsync_AfterDisable_ReturnsNewKey()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, LoginResponseDto session) = await CreateTwoFactorSessionAsync(ct);
        using HttpClient sessionClient = CreateBearerClient(session.Token!);
        string keyBefore = await AuthenticatorKeyAsync(email);
        using HttpResponseMessage disable = await PostDisableTwoFactorAsync(
            sessionClient,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );
        disable.EnsureSuccessStatusCode();

        TwoFactorSetupDto setup =
            (await sessionClient.GetFromJsonAsync<TwoFactorSetupDto>(new Uri(SetupRoute, UriKind.Relative), ct))!;

        Assert.False(string.IsNullOrEmpty(setup.SharedKey));
        Assert.NotEqual(keyBefore, setup.SharedKey);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("not.a.jwt")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.e30.")]
    public async Task TwoFactorLoginAsync_MalformedPendingToken_ReturnsUnauthorizedNotServerError(string pendingToken)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(pendingToken, "123456", ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.two-factor-session-invalid",
            ct
        );
    }

    [Fact]
    public async Task TwoFactorLoginAsync_AccessTokenUsedAsPendingToken_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Two",
            "Audience",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto login = await LoginAsync(email, ct);

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(login.Token!, "123456", ct);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.two-factor-session-invalid",
            ct
        );
    }

    [Fact]
    public async Task TwoFactorLoginAsync_PendingTokenFromBeforePasswordReset_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, _) = await CreateTwoFactorSessionAsync(ct);
        LoginResponseDto challenge = await LoginForChallengeAsync(email, ct);
        await ResetPasswordAsync(email, ct);

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(
            challenge.PendingToken!,
            await CurrentTotpAsync(email, ct),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.two-factor-session-invalid",
            ct
        );
    }

    [Fact]
    public async Task TwoFactorLoginAsync_PendingTokenAfterAWrongCode_StillIssuesSession()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, _) = await CreateTwoFactorSessionAsync(ct);
        LoginResponseDto challenge = await LoginForChallengeAsync(email, ct);
        using HttpResponseMessage wrong = await PostTwoFactorLoginAsync(challenge.PendingToken!, "not-a-code", ct);

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(
            challenge.PendingToken!,
            await CurrentTotpAsync(email, ct),
            ct
        );

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponseDto session = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
        Assert.False(string.IsNullOrEmpty(session.Token));
        Assert.False(string.IsNullOrEmpty(session.RefreshToken));
    }

    [Fact]
    public async Task TwoFactorLoginAsync_PendingTokenWithoutStampHash_ReturnsUnauthorized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (string email, _) = await CreateTwoFactorSessionAsync(ct);
        JwtSettings settings = fixture.Services.GetRequiredService<IOptions<JwtSettings>>().Value;
        string unbound;
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            unbound = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = settings.Issuer,
                Audience = $"{settings.Audience}:2fa-pending",
                Expires = TimeProvider.System.GetUtcNow().UtcDateTime.AddMinutes(5),
                Claims = new Dictionary<string, object>
                {
                    [JwtRegisteredClaimNames.Sub] = (await userManager.FindByEmailAsync(email))!.Id,
                },
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
                    SecurityAlgorithms.HmacSha256
                ),
            });
        }

        using HttpResponseMessage response = await PostTwoFactorLoginAsync(
            unbound,
            await CurrentTotpAsync(email, ct),
            ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.two-factor-session-invalid",
            ct
        );
    }

    // The stale copy stands for a login that passed its credential check just before a reset or deletion.
    [Fact]
    public async Task IssueTokenPairAsync_SecurityStampChangedAfterLoad_RefusesAndInsertsNoRow()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, string userId) = await fixture.CreatePatientClientAsync("Stale", "Stamp", ct);
        registeredClient.Dispose();
        await using AsyncServiceScope login = fixture.Services.CreateAsyncScope();
        ApplicationUser stale = (await login
            .ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>()
            .FindByIdAsync(userId))!;
        await using (AsyncServiceScope other = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = other.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await userManager.UpdateSecurityStampAsync((await userManager.FindByIdAsync(userId))!);
        }

        int before = await CountRefreshTokensAsync(userId, activeOnly: false, ct);

        Outcome<LoginResponseDto> outcome = await login
            .ServiceProvider
            .GetRequiredService<TokenIssuer>()
            .IssueTokenPairAsync(stale, "127.0.0.1", ct);

        UnauthorizedError refused = Assert.IsType<UnauthorizedError>(outcome.Value);
        Assert.Equal("auth.invalid-credentials", refused.Code);
        Assert.Equal(before, await CountRefreshTokensAsync(userId, activeOnly: false, ct));
    }

    [Fact]
    public async Task DeleteAccountAsync_ConfirmedPassword_LeavesNoActiveRefreshToken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient client, string userId, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Delete",
            "Sessions",
            ct
        );
        using HttpClient caller = client;
        LoginResponseDto second = await LoginAsync(email, ct);
        using HttpRequestMessage request = new(HttpMethod.Delete, new Uri("/api/Auth/account", UriKind.Relative))
        {
            Content = JsonContent.Create(new { password = BookingEndpointTestFixture.PatientPassword }),
        };

        using HttpResponseMessage delete = await caller.SendAsync(request, ct);
        using HttpResponseMessage refresh = await RefreshAsync(second.RefreshToken!, ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(0, await CountRefreshTokensAsync(userId, activeOnly: true, ct));
        await ProblemDetailsAssertions.AssertProblemAsync(
            refresh,
            HttpStatusCode.Forbidden,
            "auth.invalid-refresh-token",
            ct
        );
    }

    [Fact]
    public async Task LogoutAsync_TokenRotatedTwiceSince_RefusesTheCurrentToken()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Logout",
            "Chain",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto first = await LoginAsync(email, ct);
        LoginResponseDto second = await RotateAsync(first.RefreshToken!, ct);
        LoginResponseDto third = await RotateAsync(second.RefreshToken!, ct);
        using HttpClient client = CreateBearerClient(third.Token!);

        using HttpResponseMessage logout = await client.PostAsJsonAsync(
            "/api/Auth/logout",
            new RefreshTokenRequestDto { RefreshToken = first.RefreshToken! },
            ct
        );
        using HttpResponseMessage refresh = await RefreshAsync(third.RefreshToken!, ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(
            refresh,
            HttpStatusCode.Forbidden,
            "auth.invalid-refresh-token",
            ct
        );
    }

    [Fact]
    public async Task LogoutAsync_AnotherUsersRotatedToken_LeavesTheirSessionAlive()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient ownerClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Logout",
            "Owner",
            ct
        );
        ownerClient.Dispose();
        (HttpClient otherClient, _, _) = await fixture.CreatePatientClientWithEmailAsync("Logout", "Other", ct);
        using HttpClient other = otherClient;
        LoginResponseDto first = await LoginAsync(email, ct);
        LoginResponseDto second = await RotateAsync(first.RefreshToken!, ct);

        using HttpResponseMessage logout = await other.PostAsJsonAsync(
            "/api/Auth/logout",
            new RefreshTokenRequestDto { RefreshToken = first.RefreshToken! },
            ct
        );
        using HttpResponseMessage refresh = await RefreshAsync(second.RefreshToken!, ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    // The tracked rows stand for a refresh that read its token just before the password was reset.
    [Fact]
    public async Task RefreshSessionAsync_ReadBeforePasswordReset_LeavesTheNextLoginAlive()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient registeredClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Stale",
            "Refresh",
            ct
        );
        registeredClient.Dispose();
        LoginResponseDto before = await LoginAsync(email, ct);
        await using AsyncServiceScope stale = fixture.Services.CreateAsyncScope();
        string hash = HashToken(before.RefreshToken!);
        await stale
            .ServiceProvider
            .GetRequiredService<PatientBookingDbContext>()
            .RefreshTokens
            .Include(t => t.User)
            .SingleAsync(t => t.TokenHash == hash, ct);
        await ResetPasswordAsync(email, ct);
        using HttpClient client = fixture.CreateClient();
        using HttpResponseMessage login = await client.PostAsJsonAsync(
            "/api/Auth/login",
            new LoginUserDto { Email = email, Password = ReplacementPassword },
            ct
        );
        login.EnsureSuccessStatusCode();
        LoginResponseDto after = (await login.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        Outcome<LoginResponseDto> outcome = await stale
            .ServiceProvider
            .GetRequiredService<RefreshSessionHandler>()
            .HandleAsync(before.RefreshToken!, ct);
        using HttpResponseMessage refresh = await RefreshAsync(after.RefreshToken!, ct);

        ForbiddenError refused = Assert.IsType<ForbiddenError>(outcome.Value);
        Assert.Equal("auth.invalid-refresh-token", refused.Code);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    private async Task<LoginResponseDto> RotateAsync(string refreshToken, CancellationToken ct)
    {
        using HttpResponseMessage response = await RefreshAsync(refreshToken, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
    }

    private async Task<int> CountRefreshTokensAsync(string userId, bool activeOnly, CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        return await db.RefreshTokens.CountAsync(
            t => t.UserId == userId && (!activeOnly || t.RevokedAtUtc == null),
            ct
        );
    }

    private async Task ResetPasswordAsync(string email, CancellationToken ct)
    {
        ResetPasswordDto reset;
        await using (AsyncServiceScope scope = fixture.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
            string token = await userManager.GeneratePasswordResetTokenAsync(user);
            reset = new ResetPasswordDto
            {
                UserId = user.Id,
                Token = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(token)),
                NewPassword = ReplacementPassword,
            };
        }

        using HttpClient client = fixture.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/Auth/reset-password", reset, ct);
        response.EnsureSuccessStatusCode();
    }

    private async Task<(string Email, string UserId)> RegisterUnconfirmedAsync(CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/register",
            new RegisterUserDto
            {
                Email = email,
                Password = BookingEndpointTestFixture.PatientPassword,
                FirstName = "Unconfirmed",
                LastName = "Login",
            },
            ct
        );
        response.EnsureSuccessStatusCode();
        RegisteredUserDto registered = (await response.Content.ReadFromJsonAsync<RegisteredUserDto>(ct))!;
        return (email, registered.Id);
    }

    private async Task<HttpResponseMessage> PostLoginAsync(string email, string password, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        return await client.PostAsJsonAsync(
            "/api/Auth/login",
            new LoginUserDto { Email = email, Password = password },
            ct
        );
    }

    private async Task<HttpResponseMessage> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        return await client.PostAsJsonAsync(
            "/api/Auth/refresh",
            new RefreshTokenRequestDto { RefreshToken = refreshToken },
            ct
        );
    }

    private async Task<HttpResponseMessage> PostTwoFactorLoginAsync(string bearer, string code, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Auth/2fa/login", UriKind.Relative))
        {
            Content = JsonContent.Create(new TwoFactorCodeDto { Code = code }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request, ct);
    }

    private async Task<HttpClient> SignInAsync(string email, CancellationToken ct)
    {
        LoginResponseDto login = await LoginAsync(email, ct);
        HttpClient client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return client;
    }

    // A fresh patient with 2FA on, signed in through both factors so it holds a live refresh token.
    private async Task<(string Email, LoginResponseDto Session)> CreateTwoFactorSessionAsync(CancellationToken ct)
    {
        (HttpClient setupClient, _, string email) = await fixture.CreatePatientClientWithEmailAsync(
            "Two",
            "Disable",
            ct
        );
        setupClient.Dispose();
        using HttpClient enableClient = await SignInAsync(email, ct);
        using HttpResponseMessage enable = await EnableTwoFactorAsync(enableClient, ct);
        enable.EnsureSuccessStatusCode();
        LoginResponseDto challenge = await LoginForChallengeAsync(email, ct);
        using HttpResponseMessage secondFactor = await PostTwoFactorLoginAsync(
            challenge.PendingToken!,
            await CurrentTotpAsync(email, ct),
            ct
        );
        secondFactor.EnsureSuccessStatusCode();
        return (email, (await secondFactor.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!);
    }

    private async Task<string> AuthenticatorKeyAsync(string email)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await userManager.GetAuthenticatorKeyAsync((await userManager.FindByEmailAsync(email))!))!;
    }

    private HttpClient CreateBearerClient(string token)
    {
        HttpClient client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static Task<HttpResponseMessage> PostDisableTwoFactorAsync(
        HttpClient authenticatedClient,
        string currentPassword,
        CancellationToken ct
    ) => authenticatedClient.PostAsJsonAsync(DisableTwoFactorRoute, new { currentPassword }, ct);

    // Password login of a 2FA account: no token pair yet, only the pending token.
    private async Task<LoginResponseDto> LoginForChallengeAsync(string email, CancellationToken ct)
    {
        using HttpResponseMessage response = await PostLoginAsync(
            email,
            BookingEndpointTestFixture.PatientPassword,
            ct
        );
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
    }

    private static async Task<HttpResponseMessage> EnableTwoFactorAsync(
        HttpClient authenticatedClient,
        CancellationToken ct
    )
    {
        TwoFactorSetupDto setup =
            (await authenticatedClient.GetFromJsonAsync<TwoFactorSetupDto>(
                new Uri(SetupRoute, UriKind.Relative),
                ct
            ))!;
        return await authenticatedClient.PostAsJsonAsync(
            "/api/Auth/2fa/enable",
            new TwoFactorCodeDto { Code = AuthenticatorTotp.Compute(setup.SharedKey) },
            ct
        );
    }

    private async Task<string> CurrentTotpAsync(string email, CancellationToken ct)
    {
        await using AsyncServiceScope scope = fixture.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;
        ct.ThrowIfCancellationRequested();
        return AuthenticatorTotp.Compute((await userManager.GetAuthenticatorKeyAsync(user))!);
    }

    private static string Base64Url(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));

    private string PayloadJson(string userId)
    {
        JwtSettings settings = fixture.Services.GetRequiredService<IOptions<JwtSettings>>().Value;
        long exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        return $$"""{"sub":"{{userId}}","role":"Patient","iss":"{{settings.Issuer}}","aud":"{{settings.Audience}}","exp":{{exp}}}""";
    }

    // Hand-built because the 352-bit server key is too short for IdentityModel to sign HS512; HMAC itself accepts any key length.
    private string CreateHs512Token(string userId)
    {
        JwtSettings settings = fixture.Services.GetRequiredService<IOptions<JwtSettings>>().Value;
        string signingInput = $"{Base64Url("""{"alg":"HS512","typ":"JWT"}""")}.{Base64Url(PayloadJson(userId))}";
        byte[] signature = HMACSHA512.HashData(
            Encoding.UTF8.GetBytes(settings.Key),
            Encoding.UTF8.GetBytes(signingInput)
        );
        return $"{signingInput}.{Base64UrlEncoder.Encode(signature)}";
    }

    // Mirrors RefreshTokenSecrets' storage format: only the SHA-256 hex of the raw token is persisted.
    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private string CreateToken(string userId, string algorithm)
    {
        JwtSettings settings = fixture.Services.GetRequiredService<IOptions<JwtSettings>>().Value;
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            Expires = TimeProvider.System.GetUtcNow().UtcDateTime.AddMinutes(5),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userId,
                [AuthClaimTypes.Role] = "Patient",
            },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key)),
                algorithm
            ),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private async Task<LoginResponseDto> LoginAsync(string email, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/Auth/login",
            new LoginUserDto { Email = email, Password = BookingEndpointTestFixture.PatientPassword },
            ct
        );
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
    }

    private async Task<HttpResponseMessage> GetSessionsAsync(string token, CancellationToken ct)
    {
        using HttpClient client = fixture.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(SessionsRoute, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }
}
