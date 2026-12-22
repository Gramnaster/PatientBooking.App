using System;
using System.Collections.Generic;
using System.Text;
using FluentValidation;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CreateBooking;

public sealed class CreateBookingDtoValidator : AbstractValidator<CreateBookingDto>
{
    public CreateBookingDtoValidator(TimeProvider clock)
    {
        RuleFor(x => x.ClinicId).GreaterThan(0);

        // Obviously prevent past bookings
        RuleFor(x => x.AppointmentStartUtc)
            .Must(v => v > clock.GetUtcNow())
            .WithMessage("AppointmentStartUtc must be in the future.");

        // Quarter-hour slots. Anything else is no-no.
        RuleFor(x => x.AppointmentStartUtc)
            // UTC ticks catch sub-millisecond starts and odd client offsets.
            .Must(v => v.UtcTicks % (Booking.DurationStepMinutes * TimeSpan.TicksPerMinute) == 0)
            .WithMessage("AppointmentStartUtc must fall on a quarter-hour boundary (:00, :15, :30 or :45).");

        RuleFor(x => x.DurationMinutes)
            .Must(v => v is not { } minutes || Booking.ValidateDuration(minutes) is null)
            .WithMessage(BookingErrors.InvalidDuration.Detail);
    }
}
