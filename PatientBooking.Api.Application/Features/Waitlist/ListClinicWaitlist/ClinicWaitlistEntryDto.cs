using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;

/// <summary>A clinic's waitlist entry as shown to its staff.</summary>
/// <param name="Id">Waitlist entry identifier.</param>
/// <param name="PatientId">The waiting patient's identifier.</param>
/// <param name="PatientFullName">Full display name of the waiting patient.</param>
/// <param name="PreferredDateUtc">UTC date the patient wants an appointment on.</param>
/// <param name="DurationMinutes">Appointment length the patient needs, in minutes.</param>
/// <param name="Status">Where the entry is in the waitlist lifecycle.</param>
/// <param name="OfferedSlotStartUtc">Start of the offered slot, or null when no slot is offered.</param>
/// <param name="OfferedSlotEndUtc">End of the offered slot, or null when no slot is offered.</param>
/// <param name="OfferExpiresAtUtc">When the offer stops being acceptable, or null when no slot is offered.</param>
/// <param name="CreatedAtUtc">When the patient joined. Earlier entries are offered slots first.</param>
public sealed record ClinicWaitlistEntryDto(
    int Id,
    int PatientId,
    string PatientFullName,
    DateOnly PreferredDateUtc,
    int DurationMinutes,
    WaitlistStatus Status,
    DateTimeOffset? OfferedSlotStartUtc,
    DateTimeOffset? OfferedSlotEndUtc,
    DateTimeOffset? OfferExpiresAtUtc,
    DateTimeOffset CreatedAtUtc
);
