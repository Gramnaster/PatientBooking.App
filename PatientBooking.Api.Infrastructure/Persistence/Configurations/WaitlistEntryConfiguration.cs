using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class WaitlistEntryConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> builder)
    {
        builder.HasOne(w => w.Clinic).WithMany().HasForeignKey(w => w.ClinicId).OnDelete(DeleteBehavior.Restrict);

        // Cascade, unlike Booking, so waiting for a slot never blocks an account deletion.
        builder.HasOne(w => w.Patient).WithMany().HasForeignKey(w => w.PatientId).OnDelete(DeleteBehavior.Cascade);

        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(32);

        builder.Property<uint>("xmin").IsRowVersion();

        builder.ToTable(
            t => t.HasCheckConstraint(
                "CK_WaitlistEntries_OfferedHasSlot",
                "\"Status\" <> 'Offered' OR (\"OfferedSlotStartUtc\" IS NOT NULL AND \"OfferedSlotEndUtc\" IS NOT NULL AND \"OfferExpiresAtUtc\" IS NOT NULL)"
            )
        );

        // One live entry per patient, clinic and day. Finished entries never block joining again.
        builder
            .HasIndex(w => new { w.ClinicId, w.PatientId, w.PreferredDateUtc, })
            .IsUnique()
            .HasFilter("\"Status\" IN ('Waiting', 'Offered')");

        // Serves the matcher's oldest-first pick.
        builder.HasIndex(w => new { w.ClinicId, w.PreferredDateUtc, w.CreatedAtUtc, w.Id, }).HasFilter(
            "\"Status\" = 'Waiting'"
        );
    }
}
