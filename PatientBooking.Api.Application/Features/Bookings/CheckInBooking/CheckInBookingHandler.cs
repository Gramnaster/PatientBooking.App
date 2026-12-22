using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Bookings.CheckInBooking;

public sealed class CheckInBookingHandler(BookingTransition transition)
{
    public Task<Outcome<BookingLifecycleDto>> HandleAsync(int clinicId, int bookingId, CancellationToken ct) =>
        transition.ApplyAsync(clinicId, bookingId, static (booking, now) => booking.CheckIn(now), ct);
}
