using FluentValidation;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;

public sealed class JoinWaitlistDtoValidator : AbstractValidator<JoinWaitlistDto>
{
    public JoinWaitlistDtoValidator(TimeProvider clock)
    {
        RuleFor(x => x.PreferredDateUtc)
            .Must(v => WaitlistEntry.ValidatePreferredDate(v, clock.GetUtcNow()) is null)
            .WithMessage(WaitlistErrors.DateInPast.Detail);

        RuleFor(x => x.DurationMinutes)
            .Must(v => v is not { } minutes || Booking.ValidateDuration(minutes) is null)
            .WithMessage(BookingErrors.InvalidDuration.Detail);
    }
}
