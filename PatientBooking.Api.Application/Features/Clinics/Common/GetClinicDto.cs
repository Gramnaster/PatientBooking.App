using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

/// <summary>Represents a clinic returned by the API.</summary>
/// <param name="Id">Unique identifier of the clinic.</param>
/// <param name="Name">Display name of the clinic.</param>
/// <param name="Address">Street address of the clinic.</param>
public sealed record GetClinicDto(int Id, string Name, string Address);
