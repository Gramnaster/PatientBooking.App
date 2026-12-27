using System.Reflection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence.Configurations;

namespace PatientBooking.Api.Infrastructure.Persistence;

public class PatientBookingDbContext(
    DbContextOptions<PatientBookingDbContext> options,
    IPersonalDataProtector personalDataProtector,
    ILookupProtector lookupProtector
) : IdentityDbContext<ApplicationUser>(options), IPatientBookingDbContext
{
    public DbSet<Admin> Admins { get; set; } = null!;
    public DbSet<Patient> Patients { get; set; } = null!;
    public DbSet<Employee> Employees { get; set; } = null!;
    public DbSet<Clinic> Clinics { get; set; } = null!;
    public DbSet<ClinicOperatingHours> ClinicOperatingHours { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;

    public DbSet<Booking> Bookings { get; set; } = null!;
    public DbSet<BookingLineItem> BookingLineItems { get; set; } = null!;
    public DbSet<EmailOutboxMessage> EmailOutboxMessages { get; set; } = null!;
    public DbSet<SentEmailNotification> SentEmailNotifications { get; set; } = null!;
    public DbSet<WaitlistEntry> WaitlistEntries { get; set; } = null!;
    public DbSet<OutboxMessage> OutboxMessages { get; set; } = null!;
    public DbSet<InboxMessageConsumer> InboxMessageConsumers { get; set; } = null!;
    public DbSet<ClinicDailyMetrics> ClinicDailyMetrics { get; set; } = null!;
    public DbSet<ProcessedKafkaEvent> ProcessedKafkaEvents { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Identity schema Version3 also caps these four key columns at 128 characters; keep them unbounded so the passkey migration stays additive.
        builder.Entity<IdentityUserLogin<string>>(login =>
        {
            login.Property(l => l.LoginProvider).Metadata.SetMaxLength(null);
            login.Property(l => l.ProviderKey).Metadata.SetMaxLength(null);
        });
        builder.Entity<IdentityUserToken<string>>(token =>
        {
            token.Property(t => t.LoginProvider).Metadata.SetMaxLength(null);
            token.Property(t => t.Name).Metadata.SetMaxLength(null);
        });

        // Nondeterministic ICU collation: level 2 ignores case, keeps accents. Backs the case-insensitive Clinic name index.
        builder.HasCollation("case_insensitive", locale: "und-u-ks-level2", provider: "icu", deterministic: false);

        builder.ApplyConfigurationsFromAssembly(
            Assembly.GetExecutingAssembly(),
            type => type != typeof(ApplicationUserConfiguration)
        );

        builder.ApplyConfiguration(new ApplicationUserConfiguration(personalDataProtector, lookupProtector));
    }
}
