using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;

// ClinicId comes from staff within their own clinic, not the body
// IdempotencyKey travels as the Idempotency-Key request header
/// <summary>Request payload for clinic staff creating a booking on behalf of a patient.</summary>
public sealed record CreateBookingForPatientDto
{
    /// <summary>Identifier of the patient being booked (must be greater than 0).</summary>
    public required int PatientId { get; set; }
    /// <summary>Requested appointment start time in UTC, in the future and aligned to :00, :15, :30 or :45.</summary>
    public required DateTimeOffset AppointmentStartUtc { get; set; }
    /// <summary>Appointment length in minutes, 15 to 120 in steps of 15. Defaults to 30 when omitted.</summary>
    public int? DurationMinutes { get; set; }
}
