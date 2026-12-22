namespace PatientBooking.Api.Application.Features.Bookings.CreateBooking;

// PatientId is not present here. Caller's own Patient profile is resolved server-side
// so patient can never book on another patient's behalf by giving a different id
/// <summary>Request payload for a patient creating a booking for themselves.</summary>
public sealed record CreateBookingDto
{
    /// <summary>Identifier of the clinic for the appointment (must be greater than 0).</summary>
    public required int ClinicId { get; set; }
    /// <summary>Requested appointment start time in UTC, in the future and aligned to :00, :15, :30 or :45 with zero seconds and milliseconds.</summary>
    public required DateTimeOffset AppointmentStartUtc { get; set; }
    /// <summary>Appointment length in minutes, 15 to 120 in steps of 15. Defaults to 30 when omitted.</summary>
    public int? DurationMinutes { get; set; }
}
