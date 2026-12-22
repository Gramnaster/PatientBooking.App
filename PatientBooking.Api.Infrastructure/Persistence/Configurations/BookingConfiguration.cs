using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Persistence.Configurations;

public class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.HasOne(b => b.Clinic).WithMany().HasForeignKey(b => b.ClinicId).OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(b => b.Patient).WithMany().HasForeignKey(b => b.PatientId).OnDelete(DeleteBehavior.Restrict);

        builder
            .HasMany(b => b.LineItems)
            .WithOne(l => l.Booking)
            .HasForeignKey(l => l.BookingId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Property(b => b.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(BookingStatus.Scheduled);

        builder.Property<uint>("xmin").IsRowVersion();

        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "CK_Bookings_AppointmentEndAfterStart",
                "\"AppointmentEndUtc\" > \"AppointmentStartUtc\""
            );
            // An old app version cancelling after the migration would leave Status as Scheduled.
            t.HasCheckConstraint(
                "CK_Bookings_CancelledIffDeleted",
                "(\"DeletedAtUtc\" IS NOT NULL) = (\"Status\" = 'Cancelled')"
            );
        });

        // Feeds the overlap exclusion constraint, which only the migration SQL can declare.
        builder
            .Property<NpgsqlRange<DateTimeOffset>>("AppointmentPeriod")
            .HasColumnType("tstzrange")
            .HasComputedColumnSql("tstzrange(\"AppointmentStartUtc\", \"AppointmentEndUtc\", '[)')", stored: true);

        // BookingNumber uniqueness resets per clinic per day - protects ANNN sequence
        // Scoped to active rows so cancelled booking's number isn't held forever
        builder
            .HasIndex(b => new { b.ClinicId, b.AppointmentDateUtc, b.BookingNumber, })
            .IsUnique()
            .HasFilter("\"DeletedAtUtc\" IS NULL");

        // Serves the clinic's daily board.
        builder.HasIndex(b => new { b.ClinicId, b.AppointmentDateUtc, }).HasFilter("\"DeletedAtUtc\" IS NULL");

        // Scoped to PatientId, IdempotencyKey
        // Header dedupes one caller's own retries, not literal string value across every patient
        builder.HasIndex(b => new { b.PatientId, b.IdempotencyKey, }).IsUnique();

        // One FirstTimeBooking = 1 row per (PatientId, ClinicId)
        // DB-level backstop for surcharge in BookingPlacement
        // In case two requests for a patient's first visit to the same clinic land at same instant
        builder
            .HasIndex(b => new { b.PatientId, b.ClinicId, })
            .IsUnique()
            .HasFilter("\"FirstTimeBooking\" AND \"DeletedAtUtc\" IS NULL");
    }
}
