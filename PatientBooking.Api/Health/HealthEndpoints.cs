using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace PatientBooking.Api.Health;

internal static class HealthEndpoints
{
    public static WebApplication MapHealthEndpoints(this WebApplication app)
    {
        // Liveness runs no checks, so it never touches SQL Server.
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
