using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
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
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// The whole API, background services included, on the messaging collection's PostgreSQL, RabbitMQ and SMTP containers.
public sealed class WaitlistWorkflowHost : IAsyncDisposable
{
    private const string Password = "calm river lantern meadow";

    private readonly MessagingTestFixture fixture;
    private readonly string dataProtectionKeyPath = Path.Combine(Path.GetTempPath(), $"pb-dp-{Guid.NewGuid():N}");
    private readonly ConcurrentBag<HttpClient> clients = [];

    public WaitlistWorkflowHost(MessagingTestFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        this.fixture = fixture;
        Api = new SignalRHost(Configure);
        Api.StartServer();
    }

    public SignalRHost Api { get; }

    public async ValueTask DisposeAsync()
    {
        foreach (HttpClient client in clients)
        {
            client.Dispose();
        }

        await Api.DisposeAsync();
        if (Directory.Exists(dataProtectionKeyPath))
        {
            Directory.Delete(dataProtectionKeyPath, recursive: true);
        }
    }

    public async Task<int> CreateClinicAsync(CancellationToken ct)
    {
        await using PatientBookingDbContext db = fixture.CreateRawDbContext();
        Clinic clinic = Clinic.Create($"Clinic {Guid.NewGuid():N}", "1 Seed Street", DateTimeOffset.UtcNow);
        db.Clinics.Add(clinic);
        await db.SaveChangesAsync(ct);
        return clinic.Id;
    }

    public async Task<SignalRAccount> CreatePatientAsync(CancellationToken ct)
    {
        string email = $"{Guid.NewGuid():N}@patientbooking.test";
        ApplicationUser user = new()
        {
            Email = email,
            UserName = email,
            FirstName = "Test",
            LastName = "Patient",
            EmailConfirmed = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        await using (AsyncServiceScope scope = Api.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            IdentityResult created = await userManager.CreateAsync(user, Password);
            Assert.True(created.Succeeded, "Seeded account creation failed.");
        }

        await using (PatientBookingDbContext db = fixture.CreateRawDbContext())
        {
            db.Patients.Add(new Patient { UserId = user.Id, CreatedAtUtc = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(ct);
        }

        HttpClient client = new() { BaseAddress = Api.BaseAddress };
        clients.Add(client);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", SignalRClinicOpsFixture.NextClientIp());
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            new Uri("/api/Auth/login", UriKind.Relative),
            new LoginUserDto { Email = email, Password = Password },
            ct
        );
        response.EnsureSuccessStatusCode();
        LoginResponseDto login = (await response.Content.ReadFromJsonAsync<LoginResponseDto>(ct))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        return new SignalRAccount(user.Id, email, login.Token!, client);
    }

    private void Configure(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);
        builder.UseSetting(
            "ConnectionStrings:PatientBookingDbConnectionString",
            fixture.DataSource.ConnectionString
        );
        builder.UseSetting("ConnectionStrings:cache", string.Empty);
        builder.UseSetting("JwtSettings:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting("LookupProtection:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting("Cors:AllowedOrigins:0", SignalRClinicOpsFixture.AllowedCorsOrigin);
        builder.UseSetting("App:PublicBaseUrl", "https://public.test");
        builder.UseSetting("RabbitMq:HostName", fixture.RabbitMqSettings.HostName);
        builder.UseSetting("RabbitMq:Port", fixture.RabbitMqSettings.Port.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RabbitMq:UserName", fixture.RabbitMqSettings.UserName);
        builder.UseSetting("RabbitMq:Password", fixture.RabbitMqSettings.Password);
        builder.UseSetting("RabbitMq:VirtualHost", fixture.RabbitMqSettings.VirtualHost);
        builder.UseSetting("EmailSettings:SmtpHost", fixture.EmailSettings.SmtpHost);
        builder.UseSetting(
            "EmailSettings:SmtpPort",
            fixture.EmailSettings.SmtpPort.ToString(CultureInfo.InvariantCulture)
        );
        builder.UseSetting("EmailSettings:SenderName", fixture.EmailSettings.SenderName);
        builder.UseSetting("EmailSettings:SenderEmail", fixture.EmailSettings.SenderEmail);
        builder.UseSetting(
            "Waitlist:OfferTtl",
            MessagingTestFixture.OfferTtl.ToString("c", CultureInfo.InvariantCulture)
        );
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
            services.AddSingleton(fixture.DataSource);
            services.RemoveAll<DbContextOptions<PatientBookingDbContext>>();
            services.AddDbContext<PatientBookingDbContext>(
                options => options.UseNpgsql(fixture.DataSource).EnableServiceProviderCaching(false)
            );
        });
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IBreachedPasswordChecker>(new KnownBreachedPasswordChecker("Breached-P@ssw0rd1"));
            services.RemoveAll<ILoginNotificationSender>();
            services.AddSingleton<ILoginNotificationSender>(new NoOpLoginNotificationSender());
        });
    }
}
