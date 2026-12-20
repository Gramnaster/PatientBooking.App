using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;

/// <summary>Request payload for updating a clinic's operating hours for a single day.</summary>
public sealed record UpdateClinicOperatingHoursDto
{
    /// <summary>Day of the week to update.</summary>
    [Required]
    public required DayOfWeek DayOfWeek { get; set; }

    /// <summary>Opening time in HH:mm:ss format, or null when the clinic is closed.</summary>
    public TimeOnly? OpenTime { get; set; }
    /// <summary>Closing time in HH:mm:ss format (after OpenTime), or null when the clinic is closed.</summary>
    public TimeOnly? CloseTime { get; set; }
}
