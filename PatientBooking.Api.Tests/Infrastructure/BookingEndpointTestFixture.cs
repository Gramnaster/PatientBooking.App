using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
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
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// Full HTTP pipeline (real routing, JWT auth, [Authorize(Roles = "Patient")], and the real Data
// Protection stack Program.cs wires up) against one shared PostgreSQL container - not
// MessagingTestFixture's manual ServiceCollection host, and not its passthrough protectors, because
// the booking cancellation flow's response contract and encrypted-name projection need verifying
// the way a real client sees them: through routing, role authorization, and genuine ciphertext at
// rest, not a hand-assembled service call.
public sealed class BookingEndpointTestFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    // The only password the HIBP fake reports as breached.
    public const string BreachedPassword = "Breached-P@ssw0rd1";

    // The one origin Cors:AllowedOrigins admits, and the origin email links are built from.
    public const string AllowedCorsOrigin = "https://allowed.test";
    public const string PublicBaseUrl = "https://public.test";

    public const string PatientPassword = "calm river lantern meadow";

    // TimeOnly.MaxValue ends in 0.9999999 s but PostgreSQL time keeps microseconds, so the seed stops at the last whole microsecond.
    public static readonly TimeOnly EndOfDay = new(TimeOnly.MaxValue.Ticks - (TimeOnly.MaxValue.Ticks % 10));

    private readonly PostgreSqlContainer databaseContainer = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
    private readonly string jwtKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string lookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly string dataProtectionKeyPath = Path.Combine(Path.GetTempPath(), $"pb-dp-{Guid.NewGuid():N}");

    // Owned here, not by the host's container: the same instance backs the host (replaces the
    // production data source below) and every raw context, and is disposed after the host.
    private NpgsqlDataSource dataSource = null!;

    public int ClinicId { get; private set; }

    public FakeGoogleTokenValidator GoogleTokens { get; } = new();

    // For direct SQL (EXPLAIN, session settings) that EF cannot express.
    public NpgsqlDataSource DataSource => dataSource;

    public async ValueTask InitializeAsync()
    {
        await databaseContainer.StartAsync();
        dataSource = NpgsqlDataSource.Create(databaseContainer.GetConnectionString());
        await MigrateDatabaseAsync();
        await SeedClinicAsync();

        // Forces the host to build now (AdminBootstrapper.SeedAsync, hosted services, etc.) so a
        // startup failure surfaces here rather than inside the first test.
        using HttpClient warmup = CreateClient();
    }

    // IAsyncLifetime : IAsyncDisposable, so this override satisfies both - WebApplicationFactory
    // already implements IAsyncDisposable.DisposeAsync() virtually, and must still run to tear down
    // the in-process TestServer/host.
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        if (Directory.Exists(dataProtectionKeyPath))
        {
            Directory.Delete(dataProtectionKeyPath, recursive: true);
        }

        if (dataSource is not null)
        {
            await dataSource.DisposeAsync();
        }

        await databaseContainer.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);

        // Host settings, so CI needs no user secrets: Program.cs reads these eagerly, before ConfigureAppConfiguration applies.
        builder.UseSetting(
            "ConnectionStrings:PatientBookingDbConnectionString",
            databaseContainer.GetConnectionString()
        );
        builder.UseSetting("JwtSettings:Key", jwtKey);
        builder.UseSetting("LookupProtection:Key", lookupKey);
        builder.UseSetting("Cors:AllowedOrigins:0", AllowedCorsOrigin);
        builder.UseSetting("App:PublicBaseUrl", PublicBaseUrl);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeyPath"] = dataProtectionKeyPath,
                // A fresh container has no admin yet, and AdminBootstrapper throws if AdminSeed:Email
                // is set without a bootstrap password. Admin seeding is unrelated to this flow.
                ["AdminSeed:Email"] = string.Empty,
            });
        });

        // Replaces the production NpgsqlDataSource (built from configuration, which user secrets could
        // redirect) with the fixture's container-bound one. An instance registration is not disposed by
        // the container, so DisposeAsync above owns its lifetime.
        // EF Core's compiled-model cache is keyed by DbContext type by default, not by which
        // IPersonalDataProtector/ILookupProtector instance built it - running in the same process as
        // MessagingTestFixture's passthrough-protector host risks reusing a model whose value
        // converters were baked from THAT no-op protector. EnableServiceProviderCaching(false) forces
        // a fresh model here, matching the same workaround BookingProjectionTests.cs already uses.
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<NpgsqlDataSource>();
            services.AddSingleton(dataSource);
            services.RemoveAll<DbContextOptions<PatientBookingDbContext>>();
            services.AddDbContext<PatientBookingDbContext>(
                options => options.UseNpgsql(dataSource).EnableServiceProviderCaching(false)
            );
        });

        // Password login now issues a refresh token and a login email, so SMTP is faked here as HIBP and Google are.
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IBreachedPasswordChecker>(new KnownBreachedPasswordChecker(BreachedPassword));
            services.AddSingleton<IGoogleTokenValidator>(GoogleTokens);
            services.RemoveAll<ILoginNotificationSender>();
            services.AddSingleton<ILoginNotificationSender>(new NoOpLoginNotificationSender());
        });
    }

    // Registers via the real endpoint, confirms the email directly (bypassing the "click the link"
    // step - already covered by the separate email-flow review), logs in via the real endpoint, and
    // returns a ready-to-use Bearer client plus the caller's user id.
    public async Task<(HttpClient Client, string UserId)> CreatePatientClientAsync(
        string firstName,
        string lastName,
        CancellationToken ct
    )
    {
        (HttpClient client, string userId, string _) = await CreatePatientClientWithEmailAsync(firstName, lastName, ct);
        return (client, userId);
    }

    // Same as CreatePatientClientAsync, but also returns the plaintext email address. Email is
    // personal-data-protected at rest (see ApplicationUserConfiguration) - a raw-context query
    // through PassthroughPersonalDataProtector would read back ciphertext, not the address the API
    // actually used, so a test that needs to correlate against it (e.g. an outbox row's Recipient)
    // must capture it here, from the registration response, rather than re-reading it from storage.
    public async Task<(HttpClient Client, string UserId, string Email)> CreatePatientClientWithEmailAsync(
        string firstName,
        string lastName,
        CancellationToken ct
    )
    {
        HttpClient client = CreateClient();
        string email = $"{Guid.NewGuid():N}@patientbooking.test";

        RegisterUserDto registerDto = new()
        {
            Email = email,
            Password = PatientPassword,
            FirstName = firstName,
            LastName = lastName,
        };
        using HttpResponseMessage registerResponse = await client.PostAsJsonAsync(
            "/api/Auth/register",
            registerDto,
            ct
        );
        registerResponse.EnsureSuccessStatusCode();
        RegisteredUserDto registered = (await registerResponse.Content.ReadFromJsonAsync<RegisteredUserDto>(ct))!;

        await using (AsyncServiceScope scope = Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await userManager.FindByIdAsync(registered.Id) ??
                throw new InvalidOperationException("Registered user not found.");
            user.EmailConfirmed = true;
            await userManager.UpdateAsync(user);
        }

        LoginUserDto loginDto = new() { Email = email, Password = PatientPassword };
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync("/api/Auth/login", loginDto, ct);
        loginResponse.EnsureSuccessStatusCode();
        LoginResponseDto login = (await loginResponse.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return (client, registered.Id, email);
    }

    // No API creates an admin (AdminSeed is blank here), so the account and its Admin profile are written
    // directly, then signed in through the real login endpoint.
    public async Task<HttpClient> CreateAdminClientAsync(CancellationToken ct)
    {
        (string userId, string email) = await CreateConfirmedUserAsync("Admin");
        await using PatientBookingDbContext db = CreateRawDbContext();
        db.Admins.Add(new Admin { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);

        return await SignInAsync(email, ct);
    }

    // Seeds an Employee profile at the clinic (the admin API route has its own tests), then signs in as them.
    public async Task<(HttpClient Client, int EmployeeId)> CreateEmployeeClientAsync(int clinicId, CancellationToken ct)
    {
        (string userId, string email) = await CreateConfirmedUserAsync("Employee");
        await using PatientBookingDbContext db = CreateRawDbContext();
        Employee employee = new() { UserId = userId, ClinicId = clinicId, CreatedAtUtc = DateTimeOffset.UtcNow };
        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);

        return (await SignInAsync(email, ct), employee.Id);
    }

    // A patient profile without a login, for tests where staff book on someone's behalf.
    public async Task<int> CreatePatientProfileAsync(CancellationToken ct)
    {
        (string userId, _) = await CreateConfirmedUserAsync("Patient");
        await using PatientBookingDbContext db = CreateRawDbContext();
        Patient patient = new() { UserId = userId, CreatedAtUtc = DateTimeOffset.UtcNow };
        db.Patients.Add(patient);
        await db.SaveChangesAsync(ct);
        return patient.Id;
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
        IdentityResult created = await userManager.CreateAsync(user, PatientPassword);
        Assert.True(created.Succeeded, "Seeded account creation failed.");
        return (user.Id, email);
    }

    private async Task<HttpClient> SignInAsync(string email, CancellationToken ct)
    {
        HttpClient client = CreateClient();
        LoginUserDto loginDto = new() { Email = email, Password = PatientPassword };
        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync("/api/Auth/login", loginDto, ct);
        loginResponse.EnsureSuccessStatusCode();
        LoginResponseDto login = (await loginResponse.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return client;
    }

    // A fresh DbContext against the same container - used only for raw scalar SQL reads (bypassing
    // entity materialization and its value converters entirely) to inspect what's actually stored,
    // e.g. confirming a name column is genuinely ciphertext. The passthrough protectors are never
    // exercised by a raw SqlQuery<T> projection, so which implementation is registered here doesn't
    // matter for that use.
    public PatientBookingDbContext CreateRawDbContext() => CreateRawDbContext(dataSource);

    // For a test that needs a database of its own on the shared server, such as a migration test.
    public async Task<NpgsqlDataSource> CreateEmptyDatabaseAsync(CancellationToken ct)
    {
        string name = $"scratch_{Guid.NewGuid():N}";
#pragma warning disable CA2100 // The name is generated above, and an identifier cannot be a parameter.
        await using NpgsqlCommand create = dataSource.CreateCommand($"CREATE DATABASE {name}");
#pragma warning restore CA2100
        await create.ExecuteNonQueryAsync(ct);

        NpgsqlConnectionStringBuilder settings = new(databaseContainer.GetConnectionString()) { Database = name };
        return NpgsqlDataSource.Create(settings);
    }

    public static PatientBookingDbContext CreateRawDbContext(NpgsqlDataSource source)
    {
        DbContextOptions<PatientBookingDbContext> options = new DbContextOptionsBuilder<PatientBookingDbContext>()
            .UseNpgsql(source)
            .UseApplicationServiceProvider(IdentityStoreSchema.ApplicationServices)
            .Options;
        return new PatientBookingDbContext(
            options,
            new PassthroughPersonalDataProtector(),
            new PassthroughLookupProtector()
        );
    }

    private async Task MigrateDatabaseAsync()
    {
        await using PatientBookingDbContext db = CreateRawDbContext();
        await db.Database.MigrateAsync();
    }

    // One clinic, open every hour of every day, shared by every test in the collection - simplest
    // way to avoid each test needing its own operating-hours setup. Tests avoid colliding with each
    // other via distinct appointment days, not distinct clinics.
    private async Task SeedClinicAsync()
    {
        await using PatientBookingDbContext db = CreateRawDbContext();

        Clinic clinic = new("Endpoint Test Clinic", "1 Test Way");
        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            clinic.OperatingHours.Add(new ClinicOperatingHours(day, TimeOnly.MinValue, EndOfDay));
        }

        db.Clinics.Add(clinic);
        await db.SaveChangesAsync();
        ClinicId = clinic.Id;
    }
}
