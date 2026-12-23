using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.Common;

internal static class WaitlistProjections
{
    // A passed date can never be matched, so those entries drop off the lists.
    public static IQueryable<WaitlistEntry> WhereActive(this IQueryable<WaitlistEntry> query, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        return query.Where(
            e => (e.Status == WaitlistStatus.Waiting || e.Status == WaitlistStatus.Offered) && e.PreferredDateUtc >=
                today
        );
    }

    public static IQueryable<WaitlistEntryDto> ProjectToWaitlistEntryDto(this IQueryable<WaitlistEntry> query) =>
        query.Select(
            e => new WaitlistEntryDto(
                e.Id,
                e.ClinicId,
                e.Clinic!.Name,
                e.PreferredDateUtc,
                e.DurationMinutes,
                e.Status,
                e.OfferedSlotStartUtc,
                e.OfferedSlotEndUtc,
                e.OfferExpiresAtUtc,
                e.CreatedAtUtc
            )
        );
}
