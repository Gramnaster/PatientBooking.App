using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.Property(m => m.Transport).HasConversion<string>().HasMaxLength(32);

        // Pending rows only, so the dispatcher's claim stays small as history grows.
        builder.HasIndex(m => m.CreatedAtUtc).HasFilter("\"DispatchedAtUtc\" IS NULL");

        // Serves the retention purge.
        builder.HasIndex(m => m.DispatchedAtUtc).HasFilter("\"DispatchedAtUtc\" IS NOT NULL");
    }
}
