using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;

/// <summary>One booking on a clinic's daily board. Carries no patient details.</summary>
/// <param name="BookingId">The booking's own identifier, used by the check-in, start, complete, and no-show routes.</param>
/// <param name="BookingNumber">Human-readable label, unique only within its clinic and day.</param>
/// <param name="Status">Where the booking is in its visit lifecycle.</param>
/// <param name="AppointmentStartUtc">Scheduled appointment start timestamp in UTC.</param>
/// <param name="AppointmentEndUtc">Scheduled appointment end timestamp in UTC.</param>
/// <param name="CheckedInAtUtc">When the patient checked in, if they have.</param>
/// <param name="ConsultationStartedAtUtc">When the consultation started, if it has.</param>
/// <param name="CompletedAtUtc">When the consultation finished, if it has.</param>
/// <param name="QueuePosition">1-based place in the waiting queue; null unless the status is CheckedIn.</param>
public sealed record ClinicBoardSlotDto(
    int BookingId,
    string BookingNumber,
    BookingStatus Status,
    DateTimeOffset AppointmentStartUtc,
    DateTimeOffset AppointmentEndUtc,
    DateTimeOffset? CheckedInAtUtc,
    DateTimeOffset? ConsultationStartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    int? QueuePosition
);
