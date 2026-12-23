namespace PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;

/// <summary>Request payload for a patient joining a clinic's waitlist.</summary>
public sealed record JoinWaitlistDto
{
    /// <summary>UTC date the patient wants an appointment on, today or later.</summary>
    public required DateOnly PreferredDateUtc { get; init; }
    /// <summary>Appointment length in minutes, 15 to 120 in steps of 15. Defaults to 30 when omitted.</summary>
    public int? DurationMinutes { get; init; }
}
