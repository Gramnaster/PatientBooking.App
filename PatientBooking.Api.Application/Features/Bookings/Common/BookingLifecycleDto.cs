using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

/// <summary>A booking's visit state after a clinic staff action. Carries no patient details.</summary>
/// <param name="BookingId">The booking's own identifier.</param>
/// <param name="ClinicId">Clinic the booking belongs to.</param>
/// <param name="BookingNumber">Human-readable label, unique only within its clinic and day.</param>
/// <param name="Status">Where the booking is in its visit lifecycle.</param>
/// <param name="AppointmentStartUtc">Scheduled appointment start timestamp in UTC.</param>
/// <param name="AppointmentEndUtc">Scheduled appointment end timestamp in UTC.</param>
/// <param name="CheckedInAtUtc">When the patient checked in, if they have.</param>
/// <param name="ConsultationStartedAtUtc">When the consultation started, if it has.</param>
/// <param name="CompletedAtUtc">When the consultation finished, if it has.</param>
public sealed record BookingLifecycleDto(
    int BookingId,
    int ClinicId,
    string BookingNumber,
    BookingStatus Status,
    DateTimeOffset AppointmentStartUtc,
    DateTimeOffset AppointmentEndUtc,
    DateTimeOffset? CheckedInAtUtc,
    DateTimeOffset? ConsultationStartedAtUtc,
    DateTimeOffset? CompletedAtUtc
);
