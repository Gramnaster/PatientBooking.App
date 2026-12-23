namespace PatientBooking.Api.Application.Abstractions.Persistence;

// Database constraint races a use case can recover from.
public enum PersistenceConflictKind
{
    None = 0,
    BookingSlotConflict = 1,
    IdempotencyKeyConflict = 2,
    BookingNumberConflict = 3,
    FirstTimeBookingConflict = 4,
    Deadlock = 5,
    ActiveWaitlistEntryConflict = 6,
}
