using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

// One patient waiting for a slot at one clinic on one UTC date.
public class WaitlistEntry
{
    public int Id { get; init; }
    public int ClinicId { get; init; }
    public Clinic? Clinic { get; init; }
    public int PatientId { get; init; }
    public Patient? Patient { get; init; }

    public DateOnly PreferredDateUtc { get; init; }
    public int DurationMinutes { get; init; }
    public WaitlistStatus Status { get; private set; } = WaitlistStatus.Waiting;

    // Kept after Claimed, Expired and Cancelled as a record of the last offer.
    public DateTimeOffset? OfferedSlotStartUtc { get; private set; }
    public DateTimeOffset? OfferedSlotEndUtc { get; private set; }
    public DateTimeOffset? OfferExpiresAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public static WaitlistEntry Create(
        int clinicId,
        int patientId,
        DateOnly preferredDateUtc,
        int durationMinutes,
        DateTimeOffset now
    )
    {
        // Callers validate input first, so reaching either throw is a programmer error.
        if (Booking.ValidateDuration(durationMinutes) is { } invalid)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMinutes), durationMinutes, invalid.Detail);
        }

        if (ValidatePreferredDate(preferredDateUtc, now) is { } past)
        {
            throw new ArgumentOutOfRangeException(nameof(preferredDateUtc), preferredDateUtc, past.Detail);
        }

        return new WaitlistEntry
        {
            ClinicId = clinicId,
            PatientId = patientId,
            PreferredDateUtc = preferredDateUtc,
            DurationMinutes = durationMinutes,
            CreatedAtUtc = now,
        };
    }

    public static AppError? ValidatePreferredDate(DateOnly preferredDateUtc, DateTimeOffset now) =>
        preferredDateUtc < DateOnly.FromDateTime(now.UtcDateTime) ? WaitlistErrors.DateInPast : null;

    public Outcome OfferSlot(DateTimeOffset slotStartUtc, DateTimeOffset expiresAtUtc, DateTimeOffset now)
    {
        // The matcher picks the slot, so a wrong date or window is a programmer error, not a caller mistake.
        if (DateOnly.FromDateTime(slotStartUtc.UtcDateTime) != PreferredDateUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slotStartUtc),
                slotStartUtc,
                "The slot must fall on the preferred date."
            );
        }

        DateTimeOffset storedExpiry = TruncateToMicrosecond(expiresAtUtc);
        if (storedExpiry <= now || storedExpiry > slotStartUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expiresAtUtc),
                expiresAtUtc,
                "The offer must expire after now and no later than the slot start."
            );
        }

        if (Status != WaitlistStatus.Waiting)
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        Status = WaitlistStatus.Offered;
        OfferedSlotStartUtc = slotStartUtc;
        OfferedSlotEndUtc = slotStartUtc.AddMinutes(DurationMinutes);
        OfferExpiresAtUtc = storedExpiry;
        return Success.Instance;
    }

    // Accept and Expire split on the same instant, so at any time at most one of them is legal.
    public Outcome Accept(DateTimeOffset now)
    {
        if (Status != WaitlistStatus.Offered)
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        if (now >= OfferExpiresAtUtc)
        {
            return WaitlistErrors.OfferExpired;
        }

        Status = WaitlistStatus.Claimed;
        return Success.Instance;
    }

    public Outcome Expire(DateTimeOffset now)
    {
        if (Status != WaitlistStatus.Offered)
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        if (now < OfferExpiresAtUtc)
        {
            return WaitlistErrors.OfferStillActive;
        }

        Status = WaitlistStatus.Expired;
        return Success.Instance;
    }

    // The offered slot was booked by someone else; CreatedAtUtc keeps the patient's place in line.
    public Outcome ReturnToWaiting()
    {
        if (Status != WaitlistStatus.Offered)
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        Status = WaitlistStatus.Waiting;
        OfferedSlotStartUtc = null;
        OfferedSlotEndUtc = null;
        OfferExpiresAtUtc = null;
        return Success.Instance;
    }

    public Outcome Cancel()
    {
        if (Status is not (WaitlistStatus.Waiting or WaitlistStatus.Offered))
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        Status = WaitlistStatus.Cancelled;
        return Success.Instance;
    }

    // PostgreSQL keeps microseconds; the expiry message must carry exactly the value the row stores.
    private static DateTimeOffset TruncateToMicrosecond(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
}
