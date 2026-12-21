using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Tests.Infrastructure;
using Xunit;

namespace PatientBooking.Api.Tests;

// Passkey register, list, delete, and sign-in over the real pipeline, a real Valkey challenge store, and genuine ES256
// signatures from a software authenticator, so every verification path in Identity's passkey handler really runs.
[Collection(PasskeyEndpointCollection.Name)]
public sealed class PasskeyEndpointTests(PasskeyEndpointTestFixture fixture)
{
    private static readonly Uri Passkeys = new("/api/auth/passkeys", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("POST", "/api/auth/passkeys/register/options")]
    [InlineData("POST", "/api/auth/passkeys/register")]
    [InlineData("GET", "/api/auth/passkeys")]
    [InlineData("DELETE", "/api/auth/passkeys/abc")]
    public async Task AuthenticatedRoutes_WithoutToken_Return401(string method, string path)
    {
        using HttpClient client = fixture.CreateIsolatedClient();
        using HttpRequestMessage request = new(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RegisterPasskey_ValidAttestation_IsListedWithoutKeyMaterial()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);

        using HttpResponseMessage response = await user.Client.GetAsync(Passkeys, Ct);

        response.EnsureSuccessStatusCode();
        JsonElement list = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        JsonElement item = Assert.Single(list.EnumerateArray());
        Assert.Equal(authenticator.CredentialId, item.GetProperty("credentialId").GetString());
        Assert.Equal("Test device", item.GetProperty("name").GetString());
        Assert.False(item.TryGetProperty("publicKey", out _));
    }

    [Fact]
    public async Task PasskeyLogin_ValidAssertion_ReturnsWorkingTokenPair()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage login = await SignInAsync(anonymous, authenticator, CeremonyTweaks.None);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        LoginResponseDto tokens = (await login.Content.ReadFromJsonAsync<LoginResponseDto>(Ct))!;
        Assert.False(string.IsNullOrWhiteSpace(tokens.Token));
        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));

        using HttpClient authorized = fixture.CreateIsolatedClient();
        authorized.DefaultRequestHeaders.Authorization = new("Bearer", tokens.Token);
        using HttpResponseMessage list = await authorized.GetAsync(Passkeys, Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        using HttpResponseMessage refresh = await anonymous.PostAsJsonAsync(
            "/api/Auth/refresh",
            new { refreshToken = tokens.RefreshToken },
            Ct
        );
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    [Fact]
    public async Task PasskeyLogin_SameAssertionReplayed_Returns401InvalidCredentials()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);
        string assertion = authenticator.CreateAssertionCredential(optionsJson);

        using HttpResponseMessage first = await PasskeyEndpointTestFixture.PostLoginAsync(
            anonymous,
            token,
            assertion,
            Ct
        );
        using HttpResponseMessage replay = await PasskeyEndpointTestFixture.PostLoginAsync(
            anonymous,
            token,
            assertion,
            Ct
        );

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(
            replay,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task PasskeyLogin_UnknownChallengeToken_Returns401InvalidCredentials()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        (_, string optionsJson) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostLoginAsync(
            anonymous,
            NewWellFormedToken(),
            authenticator.CreateAssertionCredential(optionsJson),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_SameAttestationReplayed_Returns400()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);
        string attestation = authenticator.CreateRegistrationCredential(optionsJson);

        using HttpResponseMessage first = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            attestation,
            Ct
        );
        using HttpResponseMessage replay = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            attestation,
            Ct
        );

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await ProblemDetailsAssertions.AssertProblemAsync(
            replay,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_CrossOriginClientData_IsRejected()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(
                optionsJson,
                new CeremonyTweaks { Origin = "https://evil.test" }
            ),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(user.Client));
    }

    [Fact]
    public async Task PasskeyLogin_CrossOriginClientData_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(
            anonymous,
            authenticator,
            new CeremonyTweaks { Origin = "https://evil.test" }
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_UserVerificationFlagAbsent_IsRejected()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(optionsJson, new CeremonyTweaks { UserVerified = false }),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(user.Client));
    }

    [Fact]
    public async Task PasskeyLogin_UserVerificationFlagAbsent_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(
            anonymous,
            authenticator,
            new CeremonyTweaks { UserVerified = false }
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task PasskeyLogin_SignatureFromAnotherKey_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(
            anonymous,
            authenticator,
            new CeremonyTweaks { WrongSignature = true }
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Theory]
    [InlineData("locked-out")]
    [InlineData("unconfirmed-email")]
    [InlineData("soft-deleted")]
    public async Task PasskeyLogin_ValidAssertionForBlockedAccount_Returns401InvalidCredentials(string state)
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        switch (state)
        {
            case "locked-out":
                await fixture.LockOutUserAsync(user.UserId);
                break;
            case "unconfirmed-email":
                await fixture.UpdateUserAsync(user.UserId, u => u.EmailConfirmed = false);
                break;
            case "soft-deleted":
                await fixture.UpdateUserAsync(user.UserId, u => u.DeletedAtUtc = DateTimeOffset.UtcNow);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown account state.");
        }

        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpResponseMessage response = await SignInAsync(anonymous, authenticator, CeremonyTweaks.None);

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task PasskeyLogin_RegistrationChallengeToken_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        (string registerToken, _) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        (_, string loginOptions) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostLoginAsync(
            anonymous,
            registerToken,
            authenticator.CreateAssertionCredential(loginOptions),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_LoginChallengeToken_Returns400()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (_, string registerOptions) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        (string loginToken, _) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            loginToken,
            authenticator.CreateRegistrationCredential(registerOptions),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_StateIssuedToAnotherUser_IsRejected()
    {
        PasskeyTestUser userA = await fixture.CreateUserAsync(Ct);
        PasskeyTestUser userB = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string tokenForA, string optionsForA) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(
            userA.Client,
            Ct
        );

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            userB.Client,
            tokenForA,
            authenticator.CreateRegistrationCredential(optionsForA),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(userB.Client));
        Assert.Empty(await ListCredentialIdsAsync(userA.Client));
    }

    [Fact]
    public async Task DeletePasskey_OwnCredential_RemovesItAndBlocksLogin()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);

        using HttpResponseMessage delete = await user.Client.DeleteAsync(
            new Uri($"/api/auth/passkeys/{authenticator.CredentialId}", UriKind.Relative),
            Ct
        );

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(await ListCredentialIdsAsync(user.Client));
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpResponseMessage login = await SignInAsync(anonymous, authenticator, CeremonyTweaks.None);
        await ProblemDetailsAssertions.AssertProblemAsync(
            login,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task DeletePasskey_AnotherUsersCredential_Returns404AndKeepsIt()
    {
        PasskeyTestUser owner = await fixture.CreateUserAsync(Ct);
        PasskeyTestUser other = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(owner, Ct);

        using HttpResponseMessage response = await other.Client.DeleteAsync(
            new Uri($"/api/auth/passkeys/{authenticator.CredentialId}", UriKind.Relative),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.NotFound,
            "auth.passkey-not-found",
            Ct
        );
        Assert.Single(await ListCredentialIdsAsync(owner.Client));
    }

    [Fact]
    public async Task RegisterOptions_StoredChallenge_IsEncryptedAndExpiresWithinAMinute()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);

        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        // The options handed to the browser name the user, so a stored copy in the clear would contain the email too.
        Assert.Contains(user.Email, optionsJson, StringComparison.OrdinalIgnoreCase);
        (string? stored, TimeSpan? ttl) = await fixture.ReadStoredChallengeAsync("register", token);
        Assert.False(string.IsNullOrEmpty(stored));
        Assert.DoesNotContain(user.Email, stored, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(user.UserId, stored, StringComparison.Ordinal);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task RegisterOptions_WrongPassword_Returns401AndStoresNothing()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        int before = await fixture.CountStoredChallengesAsync("register");

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterOptionsAsync(
            user.Client,
            "not the right password at all",
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
        Assert.Equal(before, await fixture.CountStoredChallengesAsync("register"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    public async Task RegisterOptions_MissingPassword_Returns401AndStoresNothing(string body)
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        int before = await fixture.CountStoredChallengesAsync("register");
        using StringContent? content = body.Length == 0 ? null : new(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await user.Client.PostAsync(
            new Uri("/api/auth/passkeys/register/options", UriKind.Relative),
            content,
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
        Assert.Equal(before, await fixture.CountStoredChallengesAsync("register"));
    }

    [Fact]
    public async Task RegisterOptions_ExternalLoginOnlyUserWithoutPassword_ReturnsPasswordConfirmationRequired()
    {
        PasskeyTestUser user = await fixture.CreateExternalOnlyUserAsync(Ct);
        int before = await fixture.CountStoredChallengesAsync("register");

        using HttpResponseMessage response = await user.Client.PostAsync(
            new Uri("/api/auth/passkeys/register/options", UriKind.Relative),
            content: null,
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.password-confirmation-required",
            Ct
        );
        Assert.Equal(before, await fixture.CountStoredChallengesAsync("register"));
    }

    [Fact]
    public async Task RegisterOptions_WrongPasswordRepeated_CountsTowardLockout()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);

        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage wrong = await PasskeyEndpointTestFixture.PostRegisterOptionsAsync(
                user.Client,
                "still the wrong password",
                Ct
            );
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        // The account is now locked, so even the correct password is refused.
        using HttpResponseMessage correct = await PasskeyEndpointTestFixture.PostRegisterOptionsAsync(
            user.Client,
            PasskeyEndpointTestFixture.Password,
            Ct
        );
        await ProblemDetailsAssertions.AssertProblemAsync(
            correct,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_CredentialIdAlreadyRegisteredToSameUser_Returns400AndKeepsOriginal()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(optionsJson),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Equal([authenticator.CredentialId], await ListCredentialIdsAsync(user.Client));
    }

    [Fact]
    public async Task RegisterPasskey_CredentialIdAlreadyRegisteredToAnotherUser_Returns400AndDoesNotOverwrite()
    {
        PasskeyTestUser owner = await fixture.CreateUserAsync(Ct);
        PasskeyTestUser other = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(owner, Ct);
        // Sign in before the attack: building the attacker's attestation resets the authenticator's userHandle.
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        using HttpResponseMessage login = await SignInAsync(anonymous, authenticator, CeremonyTweaks.None);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        LoginResponseDto tokens = (await login.Content.ReadFromJsonAsync<LoginResponseDto>(Ct))!;
        using HttpClient asOwner = fixture.CreateIsolatedClient();
        asOwner.DefaultRequestHeaders.Authorization = new("Bearer", tokens.Token);
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(other.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            other.Client,
            token,
            authenticator.CreateRegistrationCredential(optionsJson),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(other.Client));
        Assert.Equal([authenticator.CredentialId], await ListCredentialIdsAsync(owner.Client));
        Assert.Equal([authenticator.CredentialId], await ListCredentialIdsAsync(asOwner));
    }

    [Fact]
    public async Task PasskeyLogin_SubdomainOrigin_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(
            anonymous,
            authenticator,
            new CeremonyTweaks { Origin = "https://sub.public.test" }
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_SubdomainOrigin_IsRejected()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(
                optionsJson,
                new CeremonyTweaks { Origin = "https://sub.public.test" }
            ),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(user.Client));
    }

    [Fact]
    public async Task PasskeyLogin_WrongRpIdHash_Returns401()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(
            anonymous,
            authenticator,
            new CeremonyTweaks { WrongRpIdHash = true }
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.Unauthorized,
            "auth.invalid-credentials",
            Ct
        );
    }

    [Fact]
    public async Task RegisterPasskey_WrongRpIdHash_IsRejected()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = new(new Uri(PasskeyEndpointTestFixture.PublicBaseUrl));
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetRegisterOptionsAsync(user.Client, Ct);

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(optionsJson, new CeremonyTweaks { WrongRpIdHash = true }),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.BadRequest,
            "auth.passkey-registration-failed",
            Ct
        );
        Assert.Empty(await ListCredentialIdsAsync(user.Client));
    }

    [Fact]
    public async Task PasskeyLogin_TwoFactorEnabledUser_GetsTokensWithoutTotp()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        await fixture.UpdateUserAsync(user.UserId, u => u.TwoFactorEnabled = true);
        using HttpClient anonymous = fixture.CreateIsolatedClient();

        using HttpResponseMessage response = await SignInAsync(anonymous, authenticator, CeremonyTweaks.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponseDto tokens = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(Ct))!;
        Assert.False(tokens.RequiresTwoFactor);
        Assert.Null(tokens.PendingToken);
        Assert.False(string.IsNullOrWhiteSpace(tokens.Token));
    }

    [Fact]
    public async Task PasskeyLogin_ConcurrentRequestsWithSameChallengeToken_ExactlyOneSucceeds()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using SyntheticAuthenticator authenticator = await PasskeyEndpointTestFixture.RegisterPasskeyAsync(user, Ct);
        using HttpClient anonymous = fixture.CreateIsolatedClient();
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);
        string assertion = authenticator.CreateAssertionCredential(optionsJson);

        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(
                _ => PasskeyEndpointTestFixture.PostLoginAsync(anonymous, token, assertion, Ct)
            )
        );

        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.All(
                responses.Where(response => response.StatusCode != HttpStatusCode.OK),
                response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode)
            );
        }
        finally
        {
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Theory]
    [InlineData("/api/auth/passkeys/register", "POST", 32 * 1024)]
    [InlineData("/api/auth/passkeys/login", "POST", 32 * 1024)]
    [InlineData("/api/auth/passkeys/login/options", "POST", 1024)]
    [InlineData("/api/auth/passkeys/register/options", "POST", 1024)]
    public void BodyRoutes_CarryRequestSizeLimitMetadata(string route, string method, long expectedLimit)
    {
        RouteEndpoint endpoint = fixture
            .Services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(
                candidate => string.Equals(
                    candidate.RoutePattern.RawText,
                    route,
                    StringComparison.Ordinal
                ) && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method)
            );

        IRequestSizeLimitMetadata? limit = endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>();

        Assert.NotNull(limit);
        Assert.Equal(expectedLimit, limit.MaxRequestBodySize);
    }

    [Theory]
    [InlineData("/api/auth/passkeys/login")]
    [InlineData("/api/auth/passkeys/register")]
    public async Task BodyRoutes_OversizedBody_IsRejected(string route)
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        string body = JsonSerializer.Serialize(new { challengeToken = "x", credential = new string('a', 64 * 1024) });
        using StringContent content = new(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await user.Client.PostAsync(new Uri(route, UriKind.Relative), content, Ct);

        // Whichever layer trips first (the 32 KiB body limit or the 16 KiB credential bound), the body never reaches WebAuthn parsing.
        Assert.True(
            response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
            $"Unexpected status {(int)response.StatusCode}."
        );
    }

    [Theory]
    [InlineData("abc%25def")]
    [InlineData("AAAA%3D")]
    [InlineData("AAAA==")]
    public async Task DeletePasskey_MalformedCredentialId_Returns404(string credentialId)
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);

        using HttpResponseMessage response = await user.Client.DeleteAsync(
            new Uri($"/api/auth/passkeys/{credentialId}", UriKind.Relative),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.NotFound,
            "auth.passkey-not-found",
            Ct
        );
    }

    [Fact]
    public async Task DeletePasskey_OversizedCredentialId_Returns404()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);

        using HttpResponseMessage response = await user.Client.DeleteAsync(
            new Uri($"/api/auth/passkeys/{new string('A', 1401)}", UriKind.Relative),
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(
            response,
            HttpStatusCode.NotFound,
            "auth.passkey-not-found",
            Ct
        );
    }

    private static string NewWellFormedToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static async Task<HttpResponseMessage> SignInAsync(
        HttpClient anonymous,
        SyntheticAuthenticator authenticator,
        CeremonyTweaks tweaks
    )
    {
        (string token, string optionsJson) = await PasskeyEndpointTestFixture.GetLoginOptionsAsync(anonymous, Ct);
        return await PasskeyEndpointTestFixture.PostLoginAsync(
            anonymous,
            token,
            authenticator.CreateAssertionCredential(optionsJson, tweaks),
            Ct
        );
    }

    private static async Task<List<string>> ListCredentialIdsAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync(Passkeys, Ct);
        response.EnsureSuccessStatusCode();
        JsonElement list = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return [.. list.EnumerateArray().Select(item => item.GetProperty("credentialId").GetString()!)];
    }
}

// The challenge store fails closed: with Valkey down or never configured, no passkey ceremony may start or finish.
[Collection(PasskeyEndpointCollection.Name)]
public sealed class PasskeyUnavailableEndpointTests(PasskeyEndpointTestFixture fixture)
{
    private const string Unavailable = "auth.passkeys-unavailable";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LoginOptions_ValkeyUnreachable_Returns503()
    {
        using HttpClient client = fixture.CreateUnreachableCacheClient();

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/auth/passkeys/login/options", UriKind.Relative),
            content: null,
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }

    [Fact]
    public async Task Login_ValkeyUnreachable_Returns503()
    {
        using HttpClient client = fixture.CreateUnreachableCacheClient();

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostLoginAsync(
            client,
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            "{}",
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }

    [Fact]
    public async Task RegisterOptions_ValkeyUnreachable_Returns503()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using HttpClient client = fixture.CreateUnreachableCacheClient();
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterOptionsAsync(
            client,
            PasskeyEndpointTestFixture.Password,
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }

    [Fact]
    public async Task RegisterFinish_ValkeyUnreachable_Returns503()
    {
        PasskeyTestUser user = await fixture.CreateUserAsync(Ct);
        using HttpClient client = fixture.CreateUnreachableCacheClient();
        client.DefaultRequestHeaders.Authorization = user.Client.DefaultRequestHeaders.Authorization;

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostRegisterAsync(
            client,
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            "{}",
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }

    [Fact]
    public async Task LoginOptions_NoCacheConfigured_Returns503()
    {
        using HttpClient client = fixture.CreateNoCacheClient();

        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/auth/passkeys/login/options", UriKind.Relative),
            content: null,
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }

    [Fact]
    public async Task Login_NoCacheConfigured_Returns503()
    {
        using HttpClient client = fixture.CreateNoCacheClient();

        using HttpResponseMessage response = await PasskeyEndpointTestFixture.PostLoginAsync(
            client,
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            "{}",
            Ct
        );

        await ProblemDetailsAssertions.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, Unavailable, Ct);
    }
}
