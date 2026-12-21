using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

/// <summary>A clinic with its weekly operating hours and a count of its upcoming bookings, read together.</summary>
/// <param name="Clinic">Clinic details as the GetClinic endpoint returns them.</param>
/// <param name="OperatingHours">Hours for each configured day, ordered by day of week.</param>
/// <param name="UpcomingBookingCount">Non-cancelled bookings at the clinic that start at or after the supplied instant.</param>
public sealed record ClinicDetailsReadModel(
    GetClinicDto Clinic,
    IReadOnlyList<GetClinicOperatingHoursDto> OperatingHours,
    int UpcomingBookingCount
);
