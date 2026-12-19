using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Health;

// CanConnectAsync returns false on connection failures, so no catch is needed and no error text can leak.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by AddCheck<T>.")]
internal sealed class DatabaseReadinessHealthCheck(PatientBookingDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    ) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
}
