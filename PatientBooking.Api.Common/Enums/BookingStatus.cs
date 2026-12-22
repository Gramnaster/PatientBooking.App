namespace PatientBooking.Api.Common.Enums;

/// <summary>Tracks where a booking is in its visit lifecycle.</summary>
public enum BookingStatus
{
    /// <summary>Booked and waiting for the patient to arrive.</summary>
    Scheduled = 0,
    /// <summary>The patient has arrived at the clinic.</summary>
    CheckedIn = 1,
    /// <summary>The consultation is under way.</summary>
    InConsultation = 2,
    /// <summary>The consultation has finished.</summary>
    Completed = 3,
    /// <summary>The booking was cancelled.</summary>
    Cancelled = 4,
    /// <summary>The patient did not attend.</summary>
    NoShow = 5,
}
