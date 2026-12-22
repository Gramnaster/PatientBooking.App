using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Caching;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Caching;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Endpoints;
using PatientBooking.Api.Errors;
using PatientBooking.Api.Filters;
using PatientBooking.Api.Health;
using PatientBooking.Api.Json;
using PatientBooking.Api.OpenApi;
using PatientBooking.Api.Realtime;

namespace PatientBooking.Api;

// The HTTP surface: JSON, binding, authorization policies, OpenAPI, and every IEndpoint under Features/.
internal static class ApiModule
{
    public const string CorsPolicyName = "ApiCors";
    public const string SignalRCorsPolicyName = "SignalRCors";

    private const long OutputCacheMaximumBodyBytes = 512 * 1024;
    private const long OutputCacheSizeLimitBytes = 16 * 1024 * 1024;

    public static bool IsBuildTimeOpenApiGeneration() =>
        string.Equals(Assembly.GetEntryAssembly()?.GetName().Name, "GetDocument.Insider", StringComparison.Ordinal);

    public static IServiceCollection AddApi(this IServiceCollection services, bool isBuildTimeTooling = false)
    {
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());

            // Generated metadata first; the reflection resolver already in the chain serves unlisted types (Identity API, OpenAPI).
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonSerializerContext.Default);
        });

        // Development defaults to throwing on bad requests; BindingFailureFilterFactory shapes the 400 instead.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

        services.AddProblemDetails(options => options.CustomizeProblemDetails = Problems.AddValidationCode);

        // Provider order is the server's tie-break when the client accepts several; every level defaults to Fastest. See ADR-007.
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<ZstandardCompressionProvider>();
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            // The defaults already cover application/json; ProblemDetails is the only addition.
            options.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "application/problem+json"];
        });

        // In-process response cache for the anonymous clinic GETs; the invalidator evicts it (and HybridCache) after a clinic write.
        services.AddOutputCache(options =>
        {
            options.MaximumBodySize = OutputCacheMaximumBodyBytes;
            options.SizeLimit = OutputCacheSizeLimitBytes;
            options.AddPolicy(ClinicCatalogOutputCachePolicy.Name, ClinicCatalogOutputCachePolicy.Instance);
        });
        services.AddSingleton<IClinicCacheInvalidator, ClinicCacheInvalidator>();

        ConfigureCors(services, isBuildTimeTooling);
        ConfigurePublicBaseUrl(services, isBuildTimeTooling);

        services.AddAuthorizationBuilder().AddPolicy(
            AuthorizationPolicies.AdminOrEmployee,
            policy => policy.RequireAuthenticatedUser().AddRequirements(new AdminOrEmployeeRequirement())
        );
        services.AddScoped<IAuthorizationHandler, AdminOrEmployeeAuthorizationHandler>();

        // The "ready" tag selects the checks /health/ready runs; liveness runs none.
        services.AddHealthChecks().AddCheck<DatabaseReadinessHealthCheck>("database", tags: ["ready"]);

        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<OpenApiDocumentMetadataTransformer>();
            options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
            options.AddOperationTransformer<BearerSecurityRequirementOperationTransformer>();
        });

        return services;
    }

    public static WebApplication MapApi(this WebApplication app)
    {
        // Binding failures are answered first; only fully bound requests reach body validation.
        app
            .MapGroup(string.Empty)
            .RequireCors(CorsPolicyName)
            .AddEndpointFilterFactory(BindingFailureFilterFactory.Create)
            .AddEndpointFilterFactory(RequestValidationFilterFactory.Create)
            .MapEndpoints();

        return app;
    }

    // Fail closed: no configured origin means no cross-origin access.
    private static void ConfigureCors(IServiceCollection services, bool isBuildTimeTooling)
    {
        var corsBuilder = services
            .AddOptions<CorsSettings>()
            .BindConfiguration("Cors")
            .Validate(
                settings => settings.AllowedOrigins.All(IsOrigin),
                "Cors:AllowedOrigins entries must be exact origins (http/https scheme, host, optional port; no path, query, or fragment)."
            );

        if (!isBuildTimeTooling)
        {
            corsBuilder.ValidateOnStart();
        }

        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IOptions<CorsSettings>>((cors, settings) =>
        {
            var origins = settings.Value.AllowedOrigins;

            // Unmatched paths, 429s, and the docs routes carry no endpoint policy, so they keep ApiCors.
            cors.DefaultPolicyName = CorsPolicyName;
            cors.AddPolicy(CorsPolicyName, policy =>
            {
                if (origins.Count > 0)
                {
                    policy.WithOrigins([.. origins]).AllowAnyMethod().AllowAnyHeader();
                }
            });

            // Only the hub allows credentials: SignalR clients send cookies for sticky sessions.
            cors.AddPolicy(SignalRCorsPolicyName, policy =>
            {
                if (origins.Count > 0)
                {
                    policy.WithOrigins([.. origins]).AllowAnyMethod().AllowAnyHeader().AllowCredentials();
                }
            });
        });
    }

    // Outside Development the value is required and must be an https origin, because email links append paths to it.
    private static void ConfigurePublicBaseUrl(IServiceCollection services, bool isBuildTimeTooling)
    {
        var appUrlBuilder = services
            .AddOptions<AppUrlSettings>()
            .BindConfiguration("App")
            .Validate<IHostEnvironment>(
                (settings, environment) => IsValidPublicBaseUrl(settings.PublicBaseUrl, environment.IsDevelopment()),
                "App:PublicBaseUrl must be an exact origin (scheme, host, optional port; no path, query, or fragment) and use https outside Development; it may be empty only in Development."
            );

        if (!isBuildTimeTooling)
        {
            appUrlBuilder.ValidateOnStart();
        }
    }

    private static bool IsValidPublicBaseUrl(string value, bool isDevelopment)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return isDevelopment;
        }

        // HttpContextCurrentUser strips trailing slashes the same way.
        var origin = trimmed.TrimEnd('/');
        return IsOrigin(origin) && (isDevelopment || origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }

    // Round-tripping the authority rejects "*", paths, query, and fragment.
    private static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length ==
            0 && string.Equals(uri.GetLeftPart(UriPartial.Authority), value, StringComparison.OrdinalIgnoreCase);
}
