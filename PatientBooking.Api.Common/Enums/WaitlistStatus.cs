namespace PatientBooking.Api.Common.Enums;

/// <summary>Tracks a patient's place on a clinic's waitlist.</summary>
public enum WaitlistStatus
{
    /// <summary>Waiting for a slot to open.</summary>
    Waiting = 0,
    /// <summary>A slot has been offered and can still be accepted.</summary>
    Offered = 1,
    /// <summary>The patient accepted the offer and the slot was booked.</summary>
    Claimed = 2,
    /// <summary>The offer ran out before the patient accepted it.</summary>
    Expired = 3,
    /// <summary>The patient left the waitlist.</summary>
    Cancelled = 4,
}
