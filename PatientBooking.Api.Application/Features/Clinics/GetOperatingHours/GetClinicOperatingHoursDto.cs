using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;

public sealed record GetClinicOperatingHoursDto(DayOfWeek DayOfWeek, TimeOnly? OpenTime, TimeOnly? CloseTime);
