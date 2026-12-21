using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using StackExchange.Redis;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// The full HTTP pipeline with a real Valkey behind ConnectionStrings:cache, the same registration path production uses
// (CachingModule → Aspire AddRedisDistributedCache). Kept apart from BookingEndpointTestFixture so every other suite
// still runs with no cache configured and pays nothing for a second container.
public sealed class PasskeyEndpointTestFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AllowedCorsOrigin = "https://allowed.test";
    public const string PublicBaseUrl = "https://public.test";
    public const string Password = "calm river lantern meadow";

    private const string ChallengeKeyPrefix = "passkey-challenge:";

    private readonly PostgreSqlContainer databaseContainer = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
    private readonly RedisContainer valkeyContainer = new RedisBuilder("valkey/valkey:9.2.2-alpine").Build();
    private readonly string jwtKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string lookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string dataProtectionKeyPath = Path.Combine(Path.GetTempPath(), $"pb-dp-{Guid.NewGuid():N}");
    private readonly List<WebApplicationFactory<Program>> derivedFactories = [];

    private NpgsqlDataSource dataSource = null!;
    private ConnectionMultiplexer valkey = null!;
    private string cacheConnectionString = string.Empty;
    private int clientCounter;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(databaseContainer.StartAsync(), valkeyContainer.StartAsync());
        cacheConnectionString = valkeyContainer.GetConnectionString();
        dataSource = NpgsqlDataSource.Create(databaseContainer.GetConnectionString());
        valkey = await ConnectionMultiplexer.ConnectAsync(cacheConnectionString);
        await using (PatientBookingDbContext db = CreateRawDbContext())
        {
            await db.Database.MigrateAsync();
        }

        using HttpClient warmup = CreateClient();
    }

    public override async ValueTask DisposeAsync()
    {
        foreach (WebApplicationFactory<Program> derived in derivedFactories)
        {
            await derived.DisposeAsync();
        }

        await base.DisposeAsync();

        if (Directory.Exists(dataProtectionKeyPath))
        {
            Directory.Delete(dataProtectionKeyPath, recursive: true);
        }

        if (valkey is not null)
        {
            await valkey.DisposeAsync();
        }

        if (dataSource is not null)
        {
            await dataSource.DisposeAsync();
        }

        await valkeyContainer.DisposeAsync();
        await databaseContainer.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);

        builder.UseSetting(
            "ConnectionStrings:PatientBookingDbConnectionString",
            databaseContainer.GetConnectionString()
        );
        builder.UseSetting("ConnectionStrings:cache", cacheConnectionString);
        builder.UseSetting("JwtSettings:Key", jwtKey);
        builder.UseSetting("LookupProtection:Key", lookupKey);
        builder.UseSetting("Cors:AllowedOrigins:0", AllowedCorsOrigin);
        builder.UseSetting("App:PublicBaseUrl", PublicBaseUrl);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeyPath"] = dataProtectionKeyPath,
                ["AdminSeed:Email"] = string.Empty,
            });
        });

        // Same reasoning as BookingEndpointTestFixture: a fresh EF model per host, one fixture-owned data source.
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<NpgsqlDataSource>();
            services.AddSingleton(dataSource);
            services.RemoveAll<DbContextOptions<PatientBookingDbContext>>();
            services.AddDbContext<PatientBookingDbContext>(
                options => options.UseNpgsql(dataSource).EnableServiceProviderCaching(false)
            );
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IBreachedPasswordChecker>(new KnownBreachedPasswordChecker("Breached-P@ssw0rd1"));
            services.RemoveAll<ILoginNotificationSender>();
            services.AddSingleton<ILoginNotificationSender>(new NoOpLoginNotificationSender());
        });
    }

    // Each client gets its own forwarded client IP, so the global 100-requests-a-minute limiter (partitioned by IP)
    // never throttles one test because of its neighbours. Development trusts any forwarding proxy.
    public HttpClient CreateIsolatedClient() => ApplyUniqueClientIp(CreateClient());

    // A host whose cache endpoint refuses connections: the passkey store must fail closed with 503, not throw or hang.
    public HttpClient CreateUnreachableCacheClient() => CreateDerivedClient("127.0.0.1:1");

    // A host with ConnectionStrings:cache blank: no multiplexer is registered at all.
    public HttpClient CreateNoCacheClient() => CreateDerivedClient(string.Empty);

    public async Task<PasskeyTestUser> CreateUserAsync(CancellationToken ct)
    {
        HttpClient client = CreateIsolatedClient();
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        RegisterUserDto registerDto = new()
        {
            Email = email,
            Password = Password,
            FirstName = "Pass",
            LastName = "Key",
        };
        using HttpResponseMessage registerResponse = await client.PostAsJsonAsync(
            "/api/Auth/register",
            registerDto,
            ct
        );
        registerResponse.EnsureSuccessStatusCode();
        RegisteredUserDto registered = (await registerResponse.Content.ReadFromJsonAsync<RegisteredUserDto>(ct))!;

        await UpdateUserAsync(registered.Id, user => user.EmailConfirmed = true);

        LoginUserDto loginDto = new() { Email = email, Password = Password };
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync("/api/Auth/login", loginDto, ct);
        loginResponse.EnsureSuccessStatusCode();
        LoginResponseDto login = (await loginResponse.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return new PasskeyTestUser(client, registered.Id, email);
    }

    public async Task UpdateUserAsync(string userId, Action<ApplicationUser> change)
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = await userManager.FindByIdAsync(userId) ??
            throw new InvalidOperationException("User not found.");
        change(user);
        IdentityResult result = await userManager.UpdateAsync(user);
        Assert.True(result.Succeeded, "User update failed.");
    }

    public async Task LockOutUserAsync(string userId)
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = await userManager.FindByIdAsync(userId) ??
            throw new InvalidOperationException("User not found.");
        IdentityResult result = await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1));
        Assert.True(result.Succeeded, "Lockout failed.");
    }

    // Reads one stored challenge straight from Valkey, bypassing the app, to inspect what is at rest.
    public async Task<(string? Value, TimeSpan? TimeToLive)> ReadStoredChallengeAsync(string kind, string token)
    {
        IDatabase db = valkey.GetDatabase();
        string key = string.Create(CultureInfo.InvariantCulture, $"{ChallengeKeyPrefix}{kind}:{token}");
        RedisValue value = await db.StringGetAsync(key);
        TimeSpan? ttl = await db.KeyTimeToLiveAsync(key);
        return (value.IsNull ? null : value.ToString(), ttl);
    }

    // A user who signed in with a password, then lost it: the account an external-login-only user looks like.
    public async Task<PasskeyTestUser> CreateExternalOnlyUserAsync(CancellationToken ct)
    {
        PasskeyTestUser user = await CreateUserAsync(ct);
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser stored = await userManager.FindByIdAsync(user.UserId) ??
            throw new InvalidOperationException("User not found.");
        IdentityResult result = await userManager.RemovePasswordAsync(stored);
        Assert.True(result.Succeeded, "Password removal failed.");
        return user;
    }

    // Counts the challenges currently stored in Valkey for one ceremony kind ("register" or "login").
    public async Task<int> CountStoredChallengesAsync(string kind)
    {
        IServer server = valkey.GetServer(valkey.GetEndPoints()[0]);
        int count = 0;
        await foreach (RedisKey _ in server.KeysAsync(pattern: $"{ChallengeKeyPrefix}{kind}:*"))
        {
            count++;
        }

        return count;
    }

    // POST register/options with a password body, returning the raw response so a test can assert the failure shape.
    public static Task<HttpResponseMessage> PostRegisterOptionsAsync(
        HttpClient client,
        string? currentPassword,
        CancellationToken ct
    ) => client.PostAsJsonAsync("/api/auth/passkeys/register/options", new { currentPassword }, ct);

    // POST register/options with the user's real password, returning the opaque challenge token and the WebAuthn creation options JSON.
    public static async Task<(string ChallengeToken, string OptionsJson)> GetRegisterOptionsAsync(
        HttpClient client,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await PostRegisterOptionsAsync(client, Password, ct);
        response.EnsureSuccessStatusCode();
        return await ReadOptionsAsync(response, ct);
    }

    // POST login/options (anonymous), returning the challenge token and the WebAuthn request options JSON.
    public static async Task<(string ChallengeToken, string OptionsJson)> GetLoginOptionsAsync(
        HttpClient client,
        CancellationToken ct
    )
    {
        using HttpResponseMessage response = await client.PostAsync(
            new Uri("/api/auth/passkeys/login/options", UriKind.Relative),
            content: null,
            ct
        );
        response.EnsureSuccessStatusCode();
        return await ReadOptionsAsync(response, ct);
    }

    public static Task<HttpResponseMessage> PostRegisterAsync(
        HttpClient client,
        string challengeToken,
        string credentialJson,
        CancellationToken ct
    ) =>
        client.PostAsJsonAsync(
            "/api/auth/passkeys/register",
            new { challengeToken, credential = credentialJson, name = "Test device" },
            ct
        );

    public static Task<HttpResponseMessage> PostLoginAsync(
        HttpClient client,
        string challengeToken,
        string credentialJson,
        CancellationToken ct
    ) => client.PostAsJsonAsync("/api/auth/passkeys/login", new { challengeToken, credential = credentialJson }, ct);

    // Registers a passkey for the user through the real endpoints and returns the authenticator that now holds it.
    public static async Task<SyntheticAuthenticator> RegisterPasskeyAsync(PasskeyTestUser user, CancellationToken ct)
    {
        SyntheticAuthenticator authenticator = new(new Uri(PublicBaseUrl));
        (string token, string optionsJson) = await GetRegisterOptionsAsync(user.Client, ct);
        using HttpResponseMessage response = await PostRegisterAsync(
            user.Client,
            token,
            authenticator.CreateRegistrationCredential(optionsJson),
            ct
        );
        response.EnsureSuccessStatusCode();
        return authenticator;
    }

    public PatientBookingDbContext CreateRawDbContext()
    {
        DbContextOptions<PatientBookingDbContext> options = new DbContextOptionsBuilder<PatientBookingDbContext>()
            .UseNpgsql(dataSource)
            .UseApplicationServiceProvider(IdentityStoreSchema.ApplicationServices)
            .Options;
        return new PatientBookingDbContext(
            options,
            new PassthroughPersonalDataProtector(),
            new PassthroughLookupProtector()
        );
    }

    private static async Task<(string ChallengeToken, string OptionsJson)> ReadOptionsAsync(
        HttpResponseMessage response,
        CancellationToken ct
    )
    {
        JsonElement body = (await response.Content.ReadFromJsonAsync<JsonElement>(ct));
        return (body.GetProperty("challengeToken").GetString()!, body.GetProperty("options").GetString()!);
    }

    private HttpClient CreateDerivedClient(string cacheSetting)
    {
        WebApplicationFactory<Program> derived = WithWebHostBuilder(
            builder => builder.UseSetting("ConnectionStrings:cache", cacheSetting)
        );
        derivedFactories.Add(derived);
        return ApplyUniqueClientIp(derived.CreateClient());
    }

    private HttpClient ApplyUniqueClientIp(HttpClient client)
    {
        int id = Interlocked.Increment(ref clientCounter);
        client.DefaultRequestHeaders.Add(
            "X-Forwarded-For",
            string.Create(CultureInfo.InvariantCulture, $"10.{(id >> 16) & 0xFF}.{(id >> 8) & 0xFF}.{id & 0xFF}")
        );
        return client;
    }
}

public sealed record PasskeyTestUser(HttpClient Client, string UserId, string Email);
