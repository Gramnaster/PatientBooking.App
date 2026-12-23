using System.Globalization;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public static class WaitlistErrors
{
    public static ConflictError AlreadyOnWaitlist { get; } = new(
        "waitlist.already-joined",
        "You are already on this clinic's waitlist for that date."
    );

    public static BadRequestError DateInPast { get; } = new(
        "waitlist.date-in-past",
        "The preferred date must be today or later."
    );

    public static ConflictError InvalidStatusTransition { get; } = new(
        "waitlist.invalid-status-transition",
        "The waitlist entry's current status does not allow this action."
    );

    public static ConflictError OfferChanged { get; } = new(
        "waitlist.offer-changed",
        "The offer changed since you last saw it. Reload your waitlist and accept again."
    );

    public static ConflictError OfferExpired { get; } = new("waitlist.offer-expired", "This offer has expired.");

    public static ConflictError OfferStillActive { get; } = new(
        "waitlist.offer-still-active",
        "This offer has not expired yet."
    );

    public static NotFoundError NotFound(int entryId) =>
        new("waitlist.not-found", string.Create(CultureInfo.InvariantCulture, $"Waitlist entry {entryId} not found."));
}
