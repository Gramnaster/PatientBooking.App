namespace PatientBooking.Api.Authorization;

internal static class AuthorizationPolicies
{
    // Admins reach every clinic; employees only the clinic in the route's {clinicId}.
    public const string AdminOrEmployee = nameof(AdminOrEmployee);
}
