using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.Property(m => m.Transport).HasConversion<string>().HasMaxLength(32);

        // Pending rows only, by transport, so unsent Kafka rows never slow the RabbitMQ claim.
        builder.HasIndex(m => new { m.Transport, m.CreatedAtUtc, }).HasFilter("\"DispatchedAtUtc\" IS NULL");

        // Serves the retention purge.
        builder.HasIndex(m => m.DispatchedAtUtc).HasFilter("\"DispatchedAtUtc\" IS NOT NULL");
    }
}
