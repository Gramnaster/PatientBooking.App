using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

// The locking statements LINQ cannot express. Every call must run inside the caller's open transaction.
public interface IWaitlistMatchingStore
{
    // False when this consumer already processed the message.
    Task<bool> TryClaimMessageAsync(Guid messageId, string consumerName, DateTimeOffset now, CancellationToken ct);

    // Serializes matching for one clinic and day until the transaction ends.
    Task LockClinicDateAsync(int clinicId, DateOnly dateUtc, CancellationToken ct);

    // One statement, so an accept cannot commit between the booking check and the offer check.
    Task<bool> HasOverlappingBookingOrOfferAsync(
        int clinicId,
        DateTimeOffset slotStartUtc,
        DateTimeOffset slotEndUtc,
        DateTimeOffset now,
        CancellationToken ct
    );

    // Returns the oldest waiting entry that fits, tracked and row-locked.
    Task<WaitlistEntry?> FindOldestWaitingAsync(
        int clinicId,
        DateOnly dateUtc,
        int maxDurationMinutes,
        DateTimeOffset now,
        CancellationToken ct
    );
}
