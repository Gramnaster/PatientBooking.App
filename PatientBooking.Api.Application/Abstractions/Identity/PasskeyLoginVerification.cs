using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Identity;

public sealed record PasskeyLoginVerification(ApplicationUser User, UserPasskeyInfo Passkey);
