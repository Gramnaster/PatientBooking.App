using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PatientBooking.Api.Application.Abstractions.Email;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Email;
using PatientBooking.Api.Infrastructure.Identity;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Infrastructure.Security;

namespace PatientBooking.Api.Infrastructure;

public static class InfrastructureModule
{
    private const string ConnectionStringName = "PatientBookingDbConnectionString";

    // Encrypted PII and Identity tokens are bound to this name; renaming it orphans the key ring.
    private const string DataProtectionApplicationName = "PatientBooking.Api";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is not configured");
        }

        services.AddDbContext<PatientBookingDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IPatientBookingDbContext>(sp => sp.GetRequiredService<PatientBookingDbContext>());

        AddSettings(services);
        AddPersonalDataProtection(services, configuration, environment);
        AddEmailAndMessaging(services);
        AddIdentityAdapters(services);

        return services;
    }

    private static void AddSettings(IServiceCollection services)
    {
        services
            .AddOptions<EmailSettings>()
            .BindConfiguration("EmailSettings")
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services
            .AddOptions<RabbitMqSettings>()
            .BindConfiguration("RabbitMq")
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services
            .AddOptions<LookupProtectionSettings>()
            .BindConfiguration("LookupProtection")
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Optional: an empty ClientId makes every Google ID token fail audience validation.
        services.AddOptions<GoogleAuthSettings>().BindConfiguration("Authentication:Google");
        services.AddOptions<AdminSeedSettings>().BindConfiguration("AdminSeed");
    }

    private static void AddPersonalDataProtection(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment
    )
    {
        services.AddSingleton<IPersonalDataProtector, PersonalDataProtector>();
        services.AddSingleton<ILookupProtectorKeyRing, LookupProtectorKeyRing>();
        services.AddSingleton<ILookupProtector, LookupProtector>();

        // Data Protection's own key ring, persisted to disk so keys survive app restarts
        var dataProtectionKeyPath = configuration["DataProtection:KeyPath"];
        services
            .AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToFileSystem(
                new DirectoryInfo(
                    string.IsNullOrWhiteSpace(dataProtectionKeyPath)
                        ? Path.Combine(environment.ContentRootPath, "keys")
                        : dataProtectionKeyPath
                )
            );
    }

    private static void AddEmailAndMessaging(IServiceCollection services)
    {
        services.AddSingleton<SmtpIdentityEmailSender>();
        services.AddSingleton<IEmailSender<ApplicationUser>>(sp => sp.GetRequiredService<SmtpIdentityEmailSender>());
        services.AddSingleton<IAccountEmailSender>(sp => sp.GetRequiredService<SmtpIdentityEmailSender>());
        services.AddSingleton<ILoginNotificationSender>(sp => sp.GetRequiredService<SmtpIdentityEmailSender>());
        services.AddSingleton<IEmailTransportSender>(sp => sp.GetRequiredService<SmtpIdentityEmailSender>());

        services.AddSingleton<RabbitMqConnectionProvider>();
        services.AddSingleton<IEmailEventPublisher, RabbitMqEmailPublisher>();
    }

    private static void AddIdentityAdapters(IServiceCollection services)
    {
        services.AddScoped<IPasswordSignInChecker, PasswordSignInChecker>();
        services.AddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();

        services.AddHttpClient<IBreachedPasswordChecker, HaveIBeenPwnedPasswordChecker>(client =>
        {
            const string address = "https://api.pwnedpasswords.com/";
            client.BaseAddress = new Uri(address);
        }).AddStandardResilienceHandler(options =>
        {
            options.Retry.MaxRetryAttempts = 2;
            options.Retry.Delay = TimeSpan.FromMilliseconds(200);
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);
            options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(4); // Must be >= 2x AttemptTimeout
            options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(3);
        });
    }
}
