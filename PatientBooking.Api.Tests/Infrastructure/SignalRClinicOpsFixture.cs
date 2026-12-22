using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using StackExchange.Redis;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// PostgreSQL and Valkey containers behind two Kestrel hosts that share keys, so either one accepts the other's tokens.
public sealed class SignalRClinicOpsFixture : IAsyncLifetime
{
    public const string AllowedCorsOrigin = "https://allowed.test";
    public const string ValkeyImage = "valkey/valkey:9.2.2-alpine";

    private const string Password = "calm river lantern meadow";

    private static int clientIpCounter;

    private readonly PostgreSqlContainer databaseContainer = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
    private readonly RedisContainer valkeyContainer = new RedisBuilder(ValkeyImage).Build();
    private readonly string jwtKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string lookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string dataProtectionKeyPath = Path.Combine(Path.GetTempPath(), $"pb-dp-{Guid.NewGuid():N}");
    private readonly ConcurrentBag<HttpClient> clients = [];
    private NpgsqlDataSource dataSource = null!;

    public SignalRHost HostA { get; private set; } = null!;

    public SignalRHost HostB { get; private set; } = null!;

    // The Monday at least two days out, fixed once so a run that crosses midnight UTC keeps one date.
    public static DateTimeOffset Monday { get; } = NextMonday();

    public static DateOnly Date => DateOnly.FromDateTime(Monday.UtcDateTime);

    public static string NextClientIp()
    {
        int next = Interlocked.Increment(ref clientIpCounter);
        return string.Create(CultureInfo.InvariantCulture, $"10.{(next >> 16) & 255}.{(next >> 8) & 255}.{next & 255}");
    }

    // Returns once that many instances hold the backplane subscription.
    public static async Task WaitForSubscribersAsync(string cacheConnectionString, int instances, CancellationToken ct)
    {
        ConfigurationOptions options = ConfigurationOptions.Parse(cacheConnectionString);
        options.AbortOnConnectFail = false;
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(
            deadline.Token
        );
        IServer server = connection.GetServer(connection.GetEndPoints()[0]);
        string[] channels =
        [
            "PatientBooking.SignalR.Dispatch",
            "PatientBooking.SignalR.RevokeUser",
            "PatientBooking.SignalR.BoardDirty",
        ];
        foreach (string name in channels)
        {
            RedisChannel channel = RedisChannel.Literal(name);
            while (!server.IsConnected || await server.SubscriptionSubscriberCountAsync(channel) < instances)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
        }
    }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await StartAllAsync();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    private async Task StartAllAsync()
    {
        await databaseContainer.StartAsync();
        await valkeyContainer.StartAsync();
        dataSource = NpgsqlDataSource.Create(databaseContainer.GetConnectionString());
        await using (PatientBookingDbContext db = CreateRawDbContext())
        {
            await db.Database.MigrateAsync();
        }

        HostA = CreateHost(valkeyContainer.GetConnectionString());
        HostB = CreateHost(valkeyContainer.GetConnectionString());
        await WaitForSubscribersAsync(valkeyContainer.GetConnectionString(), 2, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (HttpClient client in clients)
        {
            client.Dispose();
        }

        if (HostA is not null)
        {
            await HostA.DisposeAsync();
        }

        if (HostB is not null)
        {
            await HostB.DisposeAsync();
        }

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

    // An empty cache connection string gives a host with no Valkey and no backplane.
    public SignalRHost CreateHost(string cacheConnectionString, Action<IWebHostBuilder>? configure = null)
    {
        SignalRHost host = new(builder =>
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
            builder.UseSetting("App:PublicBaseUrl", "https://public.test");
            builder.ConfigureAppConfiguration(
                (_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["DataProtection:KeyPath"] = dataProtectionKeyPath,
                    ["AdminSeed:Email"] = string.Empty,
                })
            );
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
            configure?.Invoke(builder);
        });
        try
        {
            host.StartServer();
        }
        catch
        {
            host.Dispose();
            throw;
        }

        return host;
    }

    public HttpClient CreateHttpClient(Uri baseAddress, string? token)
    {
        HttpClient client = new() { BaseAddress = baseAddress };
        client.DefaultRequestHeaders.Add("X-Forwarded-For", NextClientIp());
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        clients.Add(client);
        return client;
    }

    // A null token provider leaves authentication to the query string.
    public static IHubConnectionBuilder HubBuilder(
        SignalRHost host,
        Func<string>? accessToken,
        string query = "",
        Action<HttpConnectionOptions>? configure = null
    )
    {
        string clientIp = NextClientIp();
        return new HubConnectionBuilder().WithUrl(new Uri(host.BaseAddress, "hubs/clinic-ops" + query), options =>
        {
            options.Headers["X-Forwarded-For"] = clientIp;
            if (accessToken is not null)
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken());
            }

            configure?.Invoke(options);
        }).AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    }

    public string MintToken(string userId, TimeSpan lifetime)
    {
        IConfiguration configuration = HostA.Services.GetRequiredService<IConfiguration>();
        DateTime now = TimeProvider.System.GetUtcNow().UtcDateTime;
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = configuration["JwtSettings:Issuer"],
            Audience = configuration["JwtSettings:Audience"],
            Claims = new Dictionary<string, object>(StringComparer.Ordinal) { [JwtRegisteredClaimNames.Sub] = userId },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(lifetime),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                SecurityAlgorithms.HmacSha256
            ),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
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

    // Seeds a clinic with the default week (Monday to Saturday, 06:00 to 22:00 UTC).
    public async Task<int> CreateClinicAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = CreateRawDbContext();
        Clinic clinic = Clinic.Create($"Clinic {Guid.NewGuid():N}", "1 Seed Street", DateTimeOffset.UtcNow);
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync(ct);
        return clinic.Id;
    }

    public async Task<SignalRAccount> CreateAdminAsync(CancellationToken ct)
    {
        (string userId, string email) = await CreateUserAsync("Test", "Admin");
        await using PatientBookingDbContext db = CreateRawDbContext();
        db.Admins.Add(new Admin { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        return await SignInAsync(userId, email, ct);
    }

    public async Task<(SignalRAccount Account, int EmployeeId)> CreateEmployeeAsync(int clinicId, CancellationToken ct)
    {
        (string userId, string email) = await CreateUserAsync("Test", "Employee");
        await using PatientBookingDbContext db = CreateRawDbContext();
        Employee employee = new() { UserId = userId, ClinicId = clinicId, CreatedAtUtc = DateTimeOffset.UtcNow };
        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);
        return (await SignInAsync(userId, email, ct), employee.Id);
    }

    public async Task<SignalRAccount> CreatePatientAsync(
        CancellationToken ct,
        string firstName = "Test",
        string lastName = "Patient"
    )
    {
        (string userId, string email) = await CreateUserAsync(firstName, lastName);
        await using PatientBookingDbContext db = CreateRawDbContext();
        db.Patients.Add(new Patient { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        return await SignInAsync(userId, email, ct);
    }

    public static async Task<HttpResponseMessage> PostBookingAsync(
        HttpClient patient,
        int clinicId,
        DateTimeOffset start,
        CancellationToken ct
    )
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/Booking", UriKind.Relative))
        {
            Content = JsonContent.Create(new { clinicId, appointmentStartUtc = start, durationMinutes = 15 }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return await patient.SendAsync(request, ct);
    }

    // Books on the primary host at the given hour of Monday and returns the booking id.
    public static async Task<int> BookAsync(SignalRAccount patient, int clinicId, int hour, CancellationToken ct)
    {
        using HttpResponseMessage response = await PostBookingAsync(
            patient.Client,
            clinicId,
            Monday.AddHours(hour),
            ct
        );
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetInt32();
    }

    public static async Task CheckInAsync(SignalRAccount staff, int clinicId, int bookingId, CancellationToken ct)
    {
        Uri uri = new(
            string.Create(CultureInfo.InvariantCulture, $"/api/clinic/{clinicId}/booking/{bookingId}/check-in"),
            UriKind.Relative
        );
        using HttpResponseMessage response = await staff.Client.PostAsync(uri, content: null, ct);
        response.EnsureSuccessStatusCode();
    }

    private static DateTimeOffset NextMonday()
    {
        DateTime day = TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(2);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        return new DateTimeOffset(day, TimeSpan.Zero);
    }

    private async Task<(string UserId, string Email)> CreateUserAsync(string firstName, string lastName)
    {
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        await using AsyncServiceScope scope = HostA.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = new()
        {
            Email = email,
            UserName = email,
            FirstName = firstName,
            LastName = lastName,
            EmailConfirmed = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        IdentityResult created = await userManager.CreateAsync(user, Password);
        Assert.True(created.Succeeded, "Seeded account creation failed.");
        return (user.Id, email);
    }

    private async Task<SignalRAccount> SignInAsync(string userId, string email, CancellationToken ct)
    {
        HttpClient client = CreateHttpClient(HostA.BaseAddress, token: null);
        LoginUserDto loginDto = new() { Email = email, Password = Password };
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/Auth/login", UriKind.Relative),
            loginDto,
            ct
        );
        response.EnsureSuccessStatusCode();
        LoginResponseDto login = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return new SignalRAccount(userId, email, login.Token!, client);
    }
}
