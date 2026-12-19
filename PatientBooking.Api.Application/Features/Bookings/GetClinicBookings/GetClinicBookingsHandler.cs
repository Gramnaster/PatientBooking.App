using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Bookings.GetClinicBookings;

public sealed class GetClinicBookingsHandler(IPatientBookingDbContext patientBookingDbContext)
{
    public async Task<Outcome<IReadOnlyList<GetBookingDto>>> HandleAsync(int clinicId, CancellationToken ct)
    {
        List<GetBookingDto> bookings = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .OrderByDescending(b => b.AppointmentStartUtc)
            .ProjectToGetBookingDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetBookingDto>>(bookings);
    }
}
