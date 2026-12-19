using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.GetClinicBooking;

public sealed class GetClinicBookingHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<GetBookingDto>> HandleAsync(int clinicId, int bookingId, CancellationToken ct)
    {
        GetBookingDto? booking = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .ProjectToGetBookingDto()
            .FirstOrDefaultAsync(ct);

        return booking is null ? BookingErrors.NotFound(bookingId) : new Success<GetBookingDto>(booking);
    }
}
