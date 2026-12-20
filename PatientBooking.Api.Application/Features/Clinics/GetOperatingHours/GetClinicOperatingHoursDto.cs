using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

/// <summary>Represents a clinic's operating hours for a single day of the week.</summary>
/// <param name="DayOfWeek">Day of the week these hours apply to.</param>
/// <param name="OpenTime">Opening time for the day, or null when the clinic is closed.</param>
/// <param name="CloseTime">Closing time for the day, or null when the clinic is closed.</param>
public sealed record GetClinicOperatingHoursDto(DayOfWeek DayOfWeek, TimeOnly? OpenTime, TimeOnly? CloseTime);
