using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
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
    private const int CommandTimeoutSeconds = 30;
    private const int DefaultMaxAutoPrepare = 128;
    private const int DefaultAutoPrepareMinUsages = 2;
    private const int DefaultMaxPoolSize = 64;

    // Encrypted PII and Identity tokens are bound to this name; renaming it orphans the key ring.
    private const string DataProtectionApplicationName = "PatientBooking.Api";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool isBuildTimeTooling = false
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        if (isBuildTimeTooling)
        {
            // Build-time OpenAPI generation inspects route metadata without connecting to PostgreSQL.
            services.AddDbContext<PatientBookingDbContext>(
                options => options.UseNpgsql("Host=localhost;Database=openapi_build")
            );
        }
        else
        {
            // Fail fast at registration; the data source re-reads the value so host setting overrides still apply.
            _ = GetConnectionString(configuration);

            // The container owns the data source and disposes it on shutdown.
            services.AddSingleton(sp => CreateDataSource(sp.GetRequiredService<IConfiguration>()));
            services.AddSingleton<IClinicReadStore>(
                sp => new ClinicReadStore(sp.GetRequiredService<NpgsqlDataSource>())
            );
            services.AddSingleton<IClinicBoardReadStore>(
                sp => new ClinicBoardReadStore(sp.GetRequiredService<NpgsqlDataSource>())
            );
            services.AddSingleton<IClinicAnalyticsReadStore>(
                sp => new ClinicAnalyticsReadStore(sp.GetRequiredService<NpgsqlDataSource>())
            );
            services.AddDbContext<PatientBookingDbContext>(
                (sp, options) => options.UseNpgsql(
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    npgsql => npgsql.CommandTimeout(CommandTimeoutSeconds)
                )
            );
        }

        services.AddScoped<IPatientBookingDbContext>(sp => sp.GetRequiredService<PatientBookingDbContext>());
        services.AddScoped<IWaitlistMatchingStore, WaitlistMatchingStore>();
        services.AddSingleton<IPersistenceErrorClassifier, PostgresErrorClassifier>();

        AddSettings(services, isBuildTimeTooling);
        AddPersonalDataProtection(services, configuration, environment, isBuildTimeTooling);
        AddEmailAndMessaging(services);
        AddIdentityAdapters(services);

        return services;
    }

    private static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is not configured");
        }

        return connectionString;
    }

    // Pool and prepare defaults apply only when the connection string leaves them unset, so explicit values win.
    // NoResetOnClose is safe: no code sets session state (SET, temp tables, session-level advisory locks) on a pooled connection.
    private static NpgsqlDataSource CreateDataSource(IConfiguration configuration)
    {
        NpgsqlDataSourceBuilder dataSourceBuilder = new(GetConnectionString(configuration));
        NpgsqlConnectionStringBuilder options = dataSourceBuilder.ConnectionStringBuilder;

        // Keys holds Npgsql's canonical keyword names, whichever alias the connection string used.
        HashSet<string> explicitKeys = new(options.Keys.OfType<string>(), StringComparer.OrdinalIgnoreCase);
        if (!explicitKeys.Contains("No Reset On Close"))
        {
            options.NoResetOnClose = true;
        }

        if (!explicitKeys.Contains("Max Auto Prepare"))
        {
            options.MaxAutoPrepare = DefaultMaxAutoPrepare;
        }

        if (!explicitKeys.Contains("Auto Prepare Min Usages"))
        {
            options.AutoPrepareMinUsages = DefaultAutoPrepareMinUsages;
        }

        if (!explicitKeys.Contains("Maximum Pool Size"))
        {
            // Never default below an explicit minimum, which Npgsql rejects.
            options.MaxPoolSize = Math.Max(DefaultMaxPoolSize, options.MinPoolSize);
        }

        return dataSourceBuilder.Build();
    }

    private static void AddSettings(IServiceCollection services, bool isBuildTimeTooling)
    {
        var emailBuilder = services
            .AddOptions<EmailSettings>()
            .BindConfiguration("EmailSettings")
            .ValidateDataAnnotations();
        var rabbitBuilder = services
            .AddOptions<RabbitMqSettings>()
            .BindConfiguration("RabbitMq")
            .ValidateDataAnnotations();
        var lookupBuilder = services
            .AddOptions<LookupProtectionSettings>()
            .BindConfiguration("LookupProtection")
            .ValidateDataAnnotations();
        var waitlistBuilder = services
            .AddOptions<WaitlistOptions>()
            .BindConfiguration("Waitlist")
            .ValidateDataAnnotations();
        var workflowBuilder = services
            .AddOptions<WorkflowMessagingOptions>()
            .BindConfiguration("WorkflowMessaging")
            .ValidateDataAnnotations();

        if (!isBuildTimeTooling)
        {
            emailBuilder.ValidateOnStart();
            rabbitBuilder.ValidateOnStart();
            lookupBuilder.ValidateOnStart();
            waitlistBuilder.ValidateOnStart();
            workflowBuilder.ValidateOnStart();
        }

        // Optional: an empty ClientId makes every Google ID token fail audience validation.
        services.AddOptions<GoogleAuthSettings>().BindConfiguration("Authentication:Google");
        services.AddOptions<AdminSeedSettings>().BindConfiguration("AdminSeed");
    }

    private static void AddPersonalDataProtection(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool isBuildTimeTooling
    )
    {
        services.AddSingleton<IPersonalDataProtector, PersonalDataProtector>();
        services.AddSingleton<ILookupProtectorKeyRing, LookupProtectorKeyRing>();
        services.AddSingleton<ILookupProtector, LookupProtector>();

        var dataProtectionBuilder = services.AddDataProtection().SetApplicationName(DataProtectionApplicationName);

        if (isBuildTimeTooling)
        {
            return;
        }

        // Data Protection's own key ring, persisted to disk so keys survive app restarts
        var dataProtectionKeyPath = configuration["DataProtection:KeyPath"];
        dataProtectionBuilder.PersistKeysToFileSystem(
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
        services.AddSingleton<IWorkflowCommandPublisher, RabbitMqWorkflowPublisher>();
        services.AddSingleton<OutboxWakeUp>();
        services.AddSingleton<IOutboxWakeUp>(sp => sp.GetRequiredService<OutboxWakeUp>());
    }

    private static void AddIdentityAdapters(IServiceCollection services)
    {
        services.AddScoped<IPasswordSignInChecker, PasswordSignInChecker>();
        services.AddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();

        // Passkeys use the stateless handler; ceremony state lives in Valkey and fails closed (503) when it is unreachable.
        services.AddSingleton<IPostConfigureOptions<IdentityPasskeyOptions>, PasskeyOptionsSetup>();
        services.TryAddScoped<IPasskeyHandler<ApplicationUser>, PasskeyHandler<ApplicationUser>>();
        services.AddScoped<IPasskeyCeremony, PasskeyCeremony>();
        services.AddSingleton<IPasskeyChallengeStore, PasskeyChallengeStore>();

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
