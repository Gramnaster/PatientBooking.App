using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class ClinicDailyMetricsConfiguration : IEntityTypeConfiguration<ClinicDailyMetrics>
{
    public void Configure(EntityTypeBuilder<ClinicDailyMetrics> builder)
    {
        // No foreign key to Clinics, so a replay cannot fail on old events.
        builder.HasKey(m => new { m.ClinicId, m.DateUtc, });
        builder.Property(m => m.ConfirmedRevenue).HasPrecision(18, 2);
    }
}
