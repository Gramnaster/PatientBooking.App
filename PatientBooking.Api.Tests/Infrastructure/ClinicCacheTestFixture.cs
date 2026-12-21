using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// The full HTTP pipeline with real PostgreSQL and a real Valkey behind ConnectionStrings:cache, for the clinic catalog caches
// (HybridCache L1 + L2, output cache). Kept apart from the booking fixture so every other suite runs with no cache configured.
public sealed class ClinicCacheTestFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AllowedCorsOrigin = "https://allowed.test";
    public const string Password = "calm river lantern meadow";

    private readonly PostgreSqlContainer databaseContainer = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
    private readonly RedisContainer valkeyContainer = new RedisBuilder("valkey/valkey:9.2.2-alpine").Build();
    private readonly string jwtKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string lookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string dataProtectionKeyPath = Path.Combine(Path.GetTempPath(), $"pb-dp-{Guid.NewGuid():N}");
    private readonly List<WebApplicationFactory<Program>> derivedFactories = [];

    private NpgsqlDataSource dataSource = null!;
    private int clientCounter;

    public ClinicSqlRecorder Sql { get; } = new();

    public NpgsqlDataSource DataSource => dataSource;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(databaseContainer.StartAsync(), valkeyContainer.StartAsync());
        dataSource = NpgsqlDataSource.Create(databaseContainer.GetConnectionString());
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
        builder.UseSetting("ConnectionStrings:cache", valkeyContainer.GetConnectionString());
        builder.UseSetting("JwtSettings:Key", jwtKey);
        builder.UseSetting("LookupProtection:Key", lookupKey);
        builder.UseSetting("Cors:AllowedOrigins:0", AllowedCorsOrigin);
        builder.UseSetting("App:PublicBaseUrl", "https://public.test");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeyPath"] = dataProtectionKeyPath,
                ["AdminSeed:Email"] = string.Empty,
            });
        });

        // A fresh EF model per host and one fixture-owned data source, plus the recorder that counts EF commands.
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<NpgsqlDataSource>();
            services.AddSingleton(dataSource);
            services.RemoveAll<DbContextOptions<PatientBookingDbContext>>();
            services.AddDbContext<PatientBookingDbContext>(
                options => options.UseNpgsql(dataSource).EnableServiceProviderCaching(false).AddInterceptors(Sql)
            );
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IBreachedPasswordChecker>(new KnownBreachedPasswordChecker("Breached-P@ssw0rd1"));
            services.RemoveAll<ILoginNotificationSender>();
            services.AddSingleton<ILoginNotificationSender>(new NoOpLoginNotificationSender());
        });
    }

    // Each client gets its own forwarded client IP, so the global 100-requests-a-minute limiter never throttles
    // one test because of its neighbours. Development trusts any forwarding proxy.
    public HttpClient CreateIsolatedClient() => ApplyUniqueClientIp(CreateClient());

    // A host whose Valkey endpoint refuses connections: the clinic caches must fail open.
    public HttpClient CreateUnreachableCacheClient() => ApplyUniqueClientIp(
        CreateDerivedFactory("127.0.0.1:1,connectTimeout=500,syncTimeout=500,abortConnect=false").CreateClient()
    );

    public async Task<HttpClient> CreateAdminClientAsync(CancellationToken ct)
    {
        (string userId, string email) = await CreateConfirmedUserAsync("Admin");
        await using PatientBookingDbContext db = CreateRawDbContext();
        db.Admins.Add(new Admin { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        return await SignInAsync(email, ct);
    }

    // A Patient has neither the Admin nor the Employee role, so every admin-route role check answers 403.
    // (A user with no profile at all cannot sign in: TokenIssuer throws.)
    public async Task<HttpClient> CreatePatientClientAsync(CancellationToken ct)
    {
        (string userId, string email) = await CreateConfirmedUserAsync("Patient");
        await using PatientBookingDbContext db = CreateRawDbContext();
        db.Patients.Add(new Patient { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        return await SignInAsync(email, ct);
    }

    // Seeds a clinic with the default week (Monday to Saturday 06:00 to 22:00, Sunday closed with NULL times).
    public async Task<int> CreateClinicAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = CreateRawDbContext();
        Clinic clinic = Clinic.Create($"Clinic {Guid.NewGuid():N}", "1 Seed Street", DateTimeOffset.UtcNow);
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync(ct);

        // A direct insert bypasses the app's invalidator, so drop any cached list that predates this clinic.
        await Services.GetRequiredService<HybridCache>().RemoveByTagAsync(ClinicCacheKeys.AllTag, ct);
        await Services.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(ClinicCacheKeys.AllTag, ct);
        return clinic.Id;
    }

    // A patient with one booking 30 days out, so the upcoming-booking count is non-zero.
    public async Task SeedFutureBookingAsync(int clinicId, CancellationToken ct)
    {
        (string userId, _) = await CreateConfirmedUserAsync("Patient");
        await using PatientBookingDbContext db = CreateRawDbContext();
        Patient patient = new() { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow };
        db.Patients.Add(patient);
        await db.SaveChangesAsync(ct);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset start = new(now.AddDays(30).Date.AddHours(10), TimeSpan.Zero);
        db.Bookings.Add(
            Booking.Create(clinicId, patient.Id, $"CC-{Guid.NewGuid():N}", start, Guid.NewGuid().ToString("N"), true, now)
        );
        await db.SaveChangesAsync(ct);
    }

    public async Task SetClinicNameDirectAsync(int clinicId, string name, CancellationToken ct)
    {
        await using NpgsqlCommand command = dataSource.CreateCommand("""UPDATE "Clinics" SET "Name" = @name WHERE "Id" = @id""");
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("id", clinicId);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Soft-deletes or restores straight in the database, so no cache is evicted.
    public async Task SetClinicDeletedDirectAsync(int clinicId, bool deleted, CancellationToken ct)
    {
        await using NpgsqlCommand command = dataSource.CreateCommand(
            """UPDATE "Clinics" SET "DeletedAtUtc" = CASE WHEN @deleted THEN now() ELSE NULL END WHERE "Id" = @id"""
        );
        command.Parameters.AddWithValue("deleted", deleted);
        command.Parameters.AddWithValue("id", clinicId);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Drops only the HybridCache entries (L1 and L2), leaving the output cache alone.
    public async Task EvictHybridCacheAsync(CancellationToken ct)
    {
        HybridCache cache = Services.GetRequiredService<HybridCache>();
        await cache.RemoveByTagAsync(ClinicCacheKeys.AllTag, ct);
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

    private async Task<(string UserId, string Email)> CreateConfirmedUserAsync(string lastName)
    {
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = new()
        {
            Email = email,
            UserName = email,
            FirstName = "Test",
            LastName = lastName,
            EmailConfirmed = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        IdentityResult created = await userManager.CreateAsync(user, Password);
        Assert.True(created.Succeeded, "Seeded account creation failed.");
        return (user.Id, email);
    }

    private async Task<HttpClient> SignInAsync(string email, CancellationToken ct)
    {
        HttpClient client = CreateIsolatedClient();
        LoginUserDto loginDto = new() { Email = email, Password = Password };
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync("/api/Auth/login", loginDto, ct);
        loginResponse.EnsureSuccessStatusCode();
        LoginResponseDto login = (await loginResponse.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return client;
    }

    private WebApplicationFactory<Program> CreateDerivedFactory(string cacheSetting)
    {
        WebApplicationFactory<Program> derived = WithWebHostBuilder(
            builder => builder.UseSetting("ConnectionStrings:cache", cacheSetting)
        );
        derivedFactories.Add(derived);
        return derived;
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
