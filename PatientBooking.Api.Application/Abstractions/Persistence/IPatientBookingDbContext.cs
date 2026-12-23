using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

// The DbContext surface Application services use; Infrastructure's PatientBookingDbContext implements it.
public interface IPatientBookingDbContext
{
    DbSet<Admin> Admins { get; }
    DbSet<Patient> Patients { get; }
    DbSet<Employee> Employees { get; }
    DbSet<Clinic> Clinics { get; }
    DbSet<ClinicOperatingHours> ClinicOperatingHours { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Booking> Bookings { get; }
    DbSet<EmailOutboxMessage> EmailOutboxMessages { get; }
    DbSet<WaitlistEntry> WaitlistEntries { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<InboxMessageConsumer> InboxMessageConsumers { get; }

    DatabaseFacade Database { get; }
    ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
