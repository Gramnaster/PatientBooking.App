using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Waitlist.Common;

/// <summary>A patient's own place on a clinic's waitlist.</summary>
/// <param name="Id">Waitlist entry identifier, used to accept an offer or leave the waitlist.</param>
/// <param name="ClinicId">Clinic the patient is waiting for.</param>
/// <param name="ClinicName">Name of that clinic.</param>
/// <param name="PreferredDateUtc">UTC date the patient wants an appointment on.</param>
/// <param name="DurationMinutes">Appointment length the patient needs, in minutes.</param>
/// <param name="Status">Where the entry is in the waitlist lifecycle.</param>
/// <param name="OfferedSlotStartUtc">Start of the offered slot, or null when no slot is offered.</param>
/// <param name="OfferedSlotEndUtc">End of the offered slot, or null when no slot is offered.</param>
/// <param name="OfferExpiresAtUtc">When the offer stops being acceptable, or null when no slot is offered.</param>
/// <param name="CreatedAtUtc">When the patient joined. Earlier entries are offered slots first.</param>
public sealed record WaitlistEntryDto(
    int Id,
    int ClinicId,
    string ClinicName,
    DateOnly PreferredDateUtc,
    int DurationMinutes,
    WaitlistStatus Status,
    DateTimeOffset? OfferedSlotStartUtc,
    DateTimeOffset? OfferedSlotEndUtc,
    DateTimeOffset? OfferExpiresAtUtc,
    DateTimeOffset CreatedAtUtc
);
