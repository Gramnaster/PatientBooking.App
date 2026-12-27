using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace PatientBooking.ServiceDefaults;

public static class ServiceDefaultsExtensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();
        builder.Services.AddServiceDiscovery();

        // No default resilience handler: the HIBP client already carries its own tuned one.
        builder.Services.ConfigureHttpClientDefaults(http => http.AddServiceDiscovery());

        return builder;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        // Liveness runs no checks, so it never touches the database.
        app
            .MapHealthChecks(
                "/health/live",
                new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteLiveAsync }
            )
            .ShortCircuit()
            .AllowAnonymous()
            .ExcludeFromDescription();

        app
            .MapHealthChecks(
                "/health/ready",
                new HealthCheckOptions
                {
                    Predicate = check => check.Tags.Contains("ready"),
                    ResponseWriter = WriteReadyAsync,
                }
            )
            .ShortCircuit()
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }

    private static void ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder
            .Services
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(builder.Environment.ApplicationName))
            .WithTracing(
                tracing => tracing
                    // ASP.NET Core 11 emits the OTel HTTP server span natively, so no instrumentation package.
                    .AddSource("Microsoft.AspNetCore")
                    // Hub method spans.
                    .AddSource("Microsoft.AspNetCore.SignalR.Server")
                    // RabbitMQ.Client 7.x emits native publish and consume spans.
                    .AddSource("RabbitMQ.Client.Publisher", "RabbitMQ.Client.Subscriber")
                    // Outbox dispatch and waitlist matching (WorkflowTelemetry).
                    .AddSource("PatientBooking.Workflows")
                    // Booking event relay and analytics projector (KafkaTelemetry).
                    .AddSource("PatientBooking.Kafka")
                    .AddHttpClientInstrumentation()
                    .AddNpgsql()
            )
            .WithMetrics(
                metrics => metrics
                    .AddMeter(
                        "Microsoft.AspNetCore.Hosting",
                        "Microsoft.AspNetCore.Server.Kestrel",
                        "Microsoft.AspNetCore.Http.Connections",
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
                    .AddNpgsqlInstrumentation()
            )
            .UseOtlpExporter();
    }

    private static void AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks();
    }

    // Status and check names only: no descriptions, exceptions, durations, or data.
    private static Task WriteLiveAsync(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(
            new Dictionary<string, object>(StringComparer.Ordinal) { ["status"] = report.Status.ToString() },
            context.RequestAborted
        );

    private static Task WriteReadyAsync(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["status"] = report.Status.ToString(),
                ["checks"] = report.Entries.ToDictionary(
                    entry => entry.Key,
                    entry => entry.Value.Status.ToString(),
                    StringComparer.Ordinal
                ),
            },
            context.RequestAborted
        );
}
