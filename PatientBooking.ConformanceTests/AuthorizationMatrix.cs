using System.Net;

namespace PatientBooking.ConformanceTests;

// Hand-written, so a new operation fails until someone picks its callers. Requests are built to change nothing.
internal static class AuthorizationMatrix
{
    private const string EmptyObject = "{}";
    private const string EmptyArray = "[]";
    private const string MissingUser = "?userId=00000000-0000-0000-0000-000000000000&token=none";
    private const string Day = "?date=2030-01-07";
    private const string DayRange = "?from=2030-01-07&to=2030-01-07";

    // Longer than the password limit, so validation stops it before a failed attempt counts toward lockout.
    private static readonly string OverlongPassword = $$"""{"currentPassword":"{{new string('a', 600)}}"}""";

    public static IReadOnlyList<OperationRule> Rules { get; } =
    [
        // Auth
        new("GET", "/api/Auth/confirm-email", AccessClass.Public, HttpStatusCode.NotFound, Query: MissingUser),
        new("POST", "/api/Auth/register", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/login", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/external", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/refresh", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/forgot-password", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/reset-password", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/resend-confirmation", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/2fa/login", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/auth/passkeys/login/options", AccessClass.Public, HttpStatusCode.OK),
        new("POST", "/api/auth/passkeys/login", AccessClass.Public, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/logout", AccessClass.AnySignedInUser, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("GET", "/api/Auth/sessions", AccessClass.AnySignedInUser, HttpStatusCode.OK),
        new("DELETE", "/api/Auth/sessions/{sessionId}", AccessClass.AnySignedInUser, HttpStatusCode.NotFound),
        new("GET", "/api/Auth/2fa/setup", AccessClass.AnySignedInUser, HttpStatusCode.OK),
        new("POST", "/api/Auth/2fa/enable", AccessClass.AnySignedInUser, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("POST", "/api/Auth/2fa/disable", AccessClass.AnySignedInUser, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("GET", "/api/auth/passkeys", AccessClass.AnySignedInUser, HttpStatusCode.OK),
        new(
            "POST",
            "/api/auth/passkeys/register/options",
            AccessClass.AnySignedInUser,
            HttpStatusCode.BadRequest,
            Body: OverlongPassword
        ),
        new(
            "POST",
            "/api/auth/passkeys/register",
            AccessClass.AnySignedInUser,
            HttpStatusCode.BadRequest,
            Body: EmptyObject
        ),
        new("DELETE", "/api/auth/passkeys/{credentialId}", AccessClass.AnySignedInUser, HttpStatusCode.NotFound),
        new("DELETE", "/api/Auth/account", AccessClass.AnySignedInUser, HttpStatusCode.BadRequest, Body: EmptyObject),
        new(
            "DELETE",
            "/api/Auth/account/permanent",
            AccessClass.AnySignedInUser,
            HttpStatusCode.BadRequest,
            Body: EmptyObject
        ),
        new("DELETE", "/api/Auth/users/{userId}", AccessClass.AdminOnly, HttpStatusCode.NotFound),
        new("DELETE", "/api/Auth/users/{userId}/permanent", AccessClass.AdminOnly, HttpStatusCode.NotFound),
        // Clinics
        new("GET", "/api/Clinic", AccessClass.Public, HttpStatusCode.OK),
        new("GET", "/api/Clinic/{id}", AccessClass.Public, HttpStatusCode.NotFound),
        new("GET", "/api/Clinic/{id}/operating-hours", AccessClass.Public, HttpStatusCode.NotFound),
        new("POST", "/api/Clinic", AccessClass.AdminOnly, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("PUT", "/api/Clinic/{id}", AccessClass.AdminOnly, HttpStatusCode.BadRequest, Body: EmptyObject),
        new(
            "PUT",
            "/api/Clinic/{id}/operating-hours",
            AccessClass.AdminOnly,
            HttpStatusCode.NotFound,
            Body: EmptyArray
        ),
        new("DELETE", "/api/Clinic/{id}", AccessClass.AdminOnly, HttpStatusCode.NotFound),
        // Employees
        new("GET", "/api/Employees", AccessClass.AdminOnly, HttpStatusCode.OK),
        new("POST", "/api/Employees", AccessClass.AdminOnly, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("GET", "/api/Employees/{id}", AccessClass.AdminOnly, HttpStatusCode.NotFound),
        new("PUT", "/api/Employees/{id}", AccessClass.AdminOnly, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("DELETE", "/api/Employees/{id}", AccessClass.AdminOnly, HttpStatusCode.NotFound),
        // Patient bookings and waitlist
        new("GET", "/api/Booking", AccessClass.PatientOnly, HttpStatusCode.OK),
        new("POST", "/api/Booking", AccessClass.PatientOnly, HttpStatusCode.BadRequest, Body: EmptyObject),
        new("GET", "/api/Booking/{id}", AccessClass.PatientOnly, HttpStatusCode.NotFound),
        new("DELETE", "/api/Booking/{id}", AccessClass.PatientOnly, HttpStatusCode.NotFound),
        new(
            "POST",
            "/api/clinic/{clinicId}/waitlist",
            AccessClass.PatientOnly,
            HttpStatusCode.BadRequest,
            Body: EmptyObject
        ),
        new("GET", "/api/waitlist/mine", AccessClass.PatientOnly, HttpStatusCode.OK),
        new("POST", "/api/waitlist/{entryId}/accept", AccessClass.PatientOnly, HttpStatusCode.NotFound),
        new("DELETE", "/api/waitlist/{entryId}", AccessClass.PatientOnly, HttpStatusCode.NotFound),
        // Clinic staff
        new("GET", "/api/clinic/{clinicId}/analytics", AccessClass.ClinicStaff, HttpStatusCode.OK, Query: DayRange),
        new("GET", "/api/clinic/{clinicId}/board", AccessClass.ClinicStaff, HttpStatusCode.OK, Query: Day),
        new("GET", "/api/clinic/{clinicId}/waitlist", AccessClass.ClinicStaff, HttpStatusCode.OK),
        new("GET", "/api/clinic/{clinicId}/booking", AccessClass.ClinicStaff, HttpStatusCode.OK),
        new(
            "POST",
            "/api/clinic/{clinicId}/booking",
            AccessClass.ClinicStaff,
            HttpStatusCode.BadRequest,
            Body: EmptyObject
        ),
        new("GET", "/api/clinic/{clinicId}/booking/{id}", AccessClass.ClinicStaff, HttpStatusCode.NotFound),
        new("DELETE", "/api/clinic/{clinicId}/booking/{id}", AccessClass.ClinicStaff, HttpStatusCode.NotFound),
        new(
            "POST",
            "/api/clinic/{clinicId}/booking/{bookingId}/check-in",
            AccessClass.ClinicStaff,
            HttpStatusCode.NotFound
        ),
        new(
            "POST",
            "/api/clinic/{clinicId}/booking/{bookingId}/start",
            AccessClass.ClinicStaff,
            HttpStatusCode.NotFound
        ),
        new(
            "POST",
            "/api/clinic/{clinicId}/booking/{bookingId}/complete",
            AccessClass.ClinicStaff,
            HttpStatusCode.NotFound
        ),
        new(
            "POST",
            "/api/clinic/{clinicId}/booking/{bookingId}/no-show",
            AccessClass.ClinicStaff,
            HttpStatusCode.NotFound
        ),
    ];
}
