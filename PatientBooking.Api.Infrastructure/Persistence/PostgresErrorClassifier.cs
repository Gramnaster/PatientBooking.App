using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Persistence;

namespace PatientBooking.Api.Infrastructure.Persistence;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddInfrastructure.")]
internal sealed class PostgresErrorClassifier : IPersistenceErrorClassifier
{
    public PersistenceConflictKind Classify(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.InnerException is not PostgresException postgres)
        {
            return PersistenceConflictKind.None;
        }

        return (postgres.SqlState, postgres.ConstraintName) switch
        {
            (PostgresErrorCodes.ExclusionViolation, "EX_Bookings_ClinicId_AppointmentPeriod") =>
                PersistenceConflictKind.BookingSlotConflict,
            (PostgresErrorCodes.UniqueViolation, "IX_Bookings_PatientId_IdempotencyKey") =>
                PersistenceConflictKind.IdempotencyKeyConflict,
            (PostgresErrorCodes.UniqueViolation, "IX_Bookings_ClinicId_AppointmentDateUtc_BookingNumber") =>
                PersistenceConflictKind.BookingNumberConflict,
            (PostgresErrorCodes.UniqueViolation, "IX_Bookings_PatientId_ClinicId") =>
                PersistenceConflictKind.FirstTimeBookingConflict,
            (PostgresErrorCodes.UniqueViolation, "IX_WaitlistEntries_ClinicId_PatientId_PreferredDateUtc") =>
                PersistenceConflictKind.ActiveWaitlistEntryConflict,
            (PostgresErrorCodes.DeadlockDetected, _) => PersistenceConflictKind.Deadlock,
            _ => PersistenceConflictKind.None,
        };
    }
}
