using System.Net;

namespace PatientBooking.ConformanceTests;

// Allowed is what a caller who is let through gets back for this harmless request.
internal sealed record OperationRule(
    string Method,
    string Path,
    AccessClass Access,
    HttpStatusCode Allowed,
    string? Body = null,
    string? Query = null
)
{
    public bool Permits(Caller caller) => Access switch
    {
        AccessClass.Public => true,
        AccessClass.AnySignedInUser => caller != Caller.Anonymous,
        AccessClass.PatientOnly => caller == Caller.Patient,
        AccessClass.AdminOnly => caller == Caller.Admin,
        AccessClass.ClinicStaff => caller is Caller.Admin or Caller.ClinicEmployee,
        _ => throw new InvalidOperationException($"Unknown access class {Access}."),
    };
}
