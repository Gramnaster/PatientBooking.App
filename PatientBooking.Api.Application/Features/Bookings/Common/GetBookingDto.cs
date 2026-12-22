using System;
using System.Collections.Generic;
using System.Text;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

/// <summary>A booking as returned to its owning patient or authorized clinic staff.</summary>
/// <param name="Id">
/// The booking's own identifier. Pass this to <c>GET /api/Booking/{id}</c> and
/// <c>DELETE /api/Booking/{id}</c> - not <paramref name="BookingNumber"/>, which resets per clinic
/// per day and is not globally unique, and not <paramref name="PatientId"/>, which identifies the
/// patient rather than the booking.
/// </param>
/// <param name="BookingNumber">Human-readable label (e.g. "A001"). Unique only within its clinic and day.</param>
/// <param name="AppointmentStartUtc">Scheduled appointment start timestamp in UTC.</param>
/// <param name="GetBookingLineItemsDto">Line items and fees attached to the booking.</param>
/// <param name="TotalPrice">Sum of all booking line-item fees.</param>
/// <param name="MedicalRecordNumber">The patient's medical record number associated with the booking.</param>
/// <param name="PatientId">The owning patient's identifier - not the booking's.</param>
/// <param name="PatientFullName">Full display name of the patient who owns the booking.</param>
/// <param name="ClinicName">Name of the clinic where the appointment is scheduled.</param>
public sealed record GetBookingDto(
    int Id,
    string BookingNumber,
    DateTimeOffset AppointmentStartUtc,
    ICollection<GetBookingLineItemDto> GetBookingLineItemsDto,
    decimal TotalPrice,
    string MedicalRecordNumber,
    int PatientId,
    string PatientFullName,
    string ClinicName
)
{
    /// <summary>Scheduled appointment end timestamp in UTC.</summary>
    public DateTimeOffset AppointmentEndUtc { get; init; }

    /// <summary>Where the booking is in its visit lifecycle.</summary>
    public BookingStatus Status { get; init; }
}
