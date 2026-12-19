using Microsoft.AspNetCore.Authorization;

namespace PatientBooking.Api.Authorization;

internal sealed class AdminOrEmployeeRequirement : IAuthorizationRequirement;
