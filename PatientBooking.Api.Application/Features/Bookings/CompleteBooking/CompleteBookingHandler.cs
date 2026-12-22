using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Bookings.CompleteBooking;

public sealed class CompleteBookingHandler(BookingTransition transition)
{
    public Task<Outcome<BookingLifecycleDto>> HandleAsync(int clinicId, int bookingId, CancellationToken ct) =>
        transition.ApplyAsync(clinicId, bookingId, static (booking, now) => booking.Complete(now), ct);
}
