using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.CreateBooking;

public sealed class CreateBookingHandler(CurrentPatientLookup currentPatient, BookingPlacement bookingPlacement)
{
    public async Task<Outcome<GetBookingDto>> HandleAsync(
        CreateBookingDto dto,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        return await bookingPlacement.PlaceAsync(
            dto.ClinicId,
            patient.Id,
            dto.AppointmentStartUtc,
            idempotencyKey,
            dto.DurationMinutes,
            ct
        );
    }
}
