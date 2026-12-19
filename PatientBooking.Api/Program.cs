using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PatientBooking.Api;
using PatientBooking.Api.Application;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Errors;
using PatientBooking.Api.Handlers;
using PatientBooking.Api.Health;
using PatientBooking.Api.Identity;
using PatientBooking.Api.Infrastructure;
using PatientBooking.Api.Infrastructure.Identity;
using PatientBooking.Api.Infrastructure.Persistence;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Events;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel
    .Information()
    .MinimumLevel
    .Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel
    .Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .MinimumLevel
    .Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
    .Enrich
    .FromLogContext()
    .Enrich
    .WithSpan()
    .WriteTo
    .Console(formatProvider: CultureInfo.InvariantCulture)
    .WriteTo
    .File("Logs/log-.txt", formatProvider: CultureInfo.InvariantCulture, rollingInterval: RollingInterval.Day)
    .CreateBootstrapLogger();

try
{
    var migrateOnly = args.Contains("--migrate", StringComparer.Ordinal);
    Log.Information(migrateOnly ? "Applying database migrations..." : "Starting the PatientBooking API...");

    var builder = WebApplication.CreateBuilder(
        args.Where(arg => !string.Equals(arg, "--migrate", StringComparison.Ordinal)).ToArray()
    );

    builder.Host.UseSerilog(
        (context, services, configuration) => configuration
            .ReadFrom
            .Configuration(context.Configuration)
            .ReadFrom
            .Services(services)
            .Enrich
            .FromLogContext()
            .Enrich
            .WithSpan()
            .Enrich
            .WithProperty("Application", builder.Environment.ApplicationName)
    );

    builder
        .Services
        .AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
        .WithTracing(
            tracing => tracing
                // ASP.NET Core 11 emits the OTel HTTP server span natively, so no instrumentation package.
                .AddSource("Microsoft.AspNetCore")
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
        )
        .WithMetrics(
            metrics => metrics
                .AddMeter(
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "Microsoft.AspNetCore.Routing",
                    "Microsoft.AspNetCore.Diagnostics",
                    "Microsoft.AspNetCore.RateLimiting",
                    "Microsoft.AspNetCore.Authentication",
                    "Microsoft.AspNetCore.Authorization",
                    "Microsoft.AspNetCore.Identity",
                    "Microsoft.AspNetCore.MemoryPool"
                )
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
        )
        .UseOtlpExporter();

    // SQL Server, Identity stores' DbContext, PII protection, SMTP, RabbitMQ, HIBP, Google
    builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);

    // Built-in Minimal API endpoints
    builder
        .Services
        .AddIdentityApiEndpoints<ApplicationUser>(options =>
        {
            options.SignIn.RequireConfirmedEmail = true;

            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            options.Lockout.AllowedForNewUsers = true;

            options.Password.RequiredLength = 8;
            options.Password.RequireDigit = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireNonAlphanumeric = true;
        })
        //.AddRoles<IdentityRole>() // Not necessary anymore
        .AddEntityFrameworkStores<PatientBookingDbContext>();

    // Adds JWT as the default scheme
    builder
        .Services
        .AddOptions<JwtSettings>()
        .BindConfiguration("JwtSettings")
        .ValidateDataAnnotations()
        .ValidateOnStart();

    // Fail fast if key is missing rather than issuing tokens none can validate
    var jwtSettings = builder.Configuration.GetSection("JwtSettings").Get<JwtSettings>() ?? new JwtSettings();
    if (string.IsNullOrWhiteSpace(jwtSettings.Key))
    {
        throw new InvalidOperationException("JwtSettings:Key is not configured");
    }

    builder
        .Services
        .AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtSettings.Issuer,
                ValidAudience = jwtSettings.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Key)),
                ClockSkew = TimeSpan.Zero, // Default is 5 mins
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var userId = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                    var db = context.HttpContext.RequestServices.GetRequiredService<PatientBookingDbContext>();
                    if (
                        string.IsNullOrEmpty(userId) ||
                        !await db.Users.AnyAsync(
                            user => user.Id == userId && user.DeletedAtUtc == null,
                            context.HttpContext.RequestAborted
                        )
                    )
                    {
                        context.Fail("Account is unavailable.");
                    }
                },
            };
        });

    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

    // Feature-slice handlers and their FluentValidation validators
    builder.Services.AddApplication();

    // Singletons
    builder.Services.AddSingleton(TimeProvider.System);

    // Outbox → RabbitMQ → SMTP background pipeline
    builder.Services.AddHostedService<EmailDeliveryConsumer>();
    builder.Services.AddHostedService<EmailOutboxDispatcher>();

    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

    // Partitioned by client IP - must stay after UseForwardedHeaders so RemoteIpAddress is real, not Traefik's.
    builder.Services.AddRateLimiter(options =>
    {
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(
            httpContext => RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 100,
                    Window = TimeSpan.FromMinutes(1),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 10, // a few excess requests wait for the next window instead of an instant 429
                }
            )
        );

        options.OnRejected = async (context, cancellationToken) =>
        {
            var clientIp = context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            Log.Warning(
                "Rate limit exceeded for {ClientIp} on {RequestPath}.",
                clientIp,
                context.HttpContext.Request.Path.Value
            );

            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

            var problemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = "Rate limit exceeded. Try again shortly.",
            };

            // Token bucket/concurrency limiters don't expose this metadata, only fixed/sliding-window ones.
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                var retryAfterSeconds = (int)retryAfter.TotalSeconds;
                context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(
                    CultureInfo.InvariantCulture
                );
                problemDetails.Extensions["retryAfterSeconds"] = retryAfterSeconds;
            }

            var problemDetailsService = context
                .HttpContext
                .RequestServices
                .GetRequiredService<IProblemDetailsService>();
            await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context.HttpContext,
                ProblemDetails = problemDetails,
            });
        };
    });

    // Minimal API surface: JSON, binding, authorization policies (AddAuthorizationBuilder), and OpenAPI
    builder.Services.AddApi();

    var app = builder.Build();

    if (migrateOnly)
    {
        await using (app)
        {
            await using var migrationScope = app.Services.CreateAsyncScope();
            var migrationDb = migrationScope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
            await migrationDb.Database.MigrateAsync();
            Log.Information("Database migrations completed successfully.");
        }

        return;
    }

    await using (var scope = app.Services.CreateAsyncScope())
    {
        await AdminBootstrapper.SeedAsync(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>(),
            scope.ServiceProvider.GetRequiredService<IOptions<AdminSeedSettings>>().Value,
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            app.Logger
        );
    }

    // First in the pipeline so it wraps every downstream middleware and endpoint
    app.UseExceptionHandler();

    // Gives an empty 401, 403, 404, or 415 a ProblemDetails body; every other empty status passes through unchanged.
    app.UseStatusCodePages(Problems.WriteEmptyStatusProblemAsync);

    // Identity's built-in endpoints need different prefix or the two will collide
    app.MapGroup("api/defaultauth").ExcludeFromDescription().MapIdentityApi<ApplicationUser>();

    // Configure the HTTP request pipeline.
    // Public in every environment, not just Development - solo project, doubles as API docs.
    app.MapOpenApi();
    app.MapScalarApiReference();

    // Trusts Traefik's forwarded scheme so email links use https:// not http:// - safe since ufw blocks external access to Kestrel's port.
    var forwardedHeadersOptions = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    };
    forwardedHeadersOptions.KnownIPNetworks.Clear();
    forwardedHeadersOptions.KnownProxies.Clear();
    app.UseForwardedHeaders(forwardedHeadersOptions);

    // After forwarded headers so Request.IsHttps reflects Traefik's scheme; skipped in Development so localhost HTTP stays usable.
    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    // Before the rate limiter so its 429 ProblemDetails bodies are compressed too.
    app.UseResponseCompression();

    // Before the rate limiter so a 429 carries CORS headers, and before authentication so preflights are answered without a token.
    app.UseCors(ApiModule.CorsPolicyName);

    app.UseRateLimiter();

    app.UseHttpsRedirection();

    app.UseAuthentication();
    app.UseAuthorization();

    // Short-circuited probes bypass auth, rate limiting, and OpenAPI.
    app.MapHealthEndpoints();

    // Every IEndpoint under Features/, discovered by MapEndpoints()
    app.MapApi();

    Log.Information("PatientBooking API started successfully");

    await app.RunAsync().ConfigureAwait(true);
}
catch (HostAbortedException ex)
{
    Log.Debug(ex, "Some EFCore issue");
}
// Host boundary: log any startup/run crash as fatal and exit non-zero.
#pragma warning disable CA1031
catch (Exception ex)
#pragma warning restore CA1031
{
    Log.Fatal(ex, "Application terminated unexpectedly.");
    Environment.ExitCode = 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

// Exposes the top-level statements' compiler-generated Program class to WebApplicationFactory<Program> in tests.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1515", Justification = "WebApplicationFactory<Program> in the test assembly needs it public.")]
public partial class Program
{
    protected Program()
    { }
}
