using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class ProcessedKafkaEventConfiguration : IEntityTypeConfiguration<ProcessedKafkaEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedKafkaEvent> builder)
    {
        builder.HasKey(e => new { e.ConsumerGroup, e.EventId, });
        builder.Property(e => e.ConsumerGroup).HasMaxLength(64);
    }
}
