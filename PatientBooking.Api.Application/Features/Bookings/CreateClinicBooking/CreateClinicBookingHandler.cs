using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;

// Staff path: books for a named patient, so it never consults the caller's own Patient profile.
public sealed class CreateClinicBookingHandler(
    IPatientBookingDbContext patientBookingDbContext,
    BookingPlacement bookingPlacement
)
{
    public async Task<Outcome<GetBookingDto>> HandleAsync(
        int clinicId,
        CreateBookingForPatientDto dto,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        bool patientExists = await patientBookingDbContext.Patients.AnyAsync(
            p => p.Id == dto.PatientId && p.DeletedAtUtc == null,
            ct
        );

        if (!patientExists)
        {
            return BookingErrors.PatientNotFound(dto.PatientId);
        }

        return await bookingPlacement.PlaceAsync(
            clinicId,
            dto.PatientId,
            dto.AppointmentStartUtc,
            idempotencyKey,
            dto.DurationMinutes,
            ct
        );
    }
}
