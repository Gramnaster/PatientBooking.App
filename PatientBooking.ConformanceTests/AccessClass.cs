namespace PatientBooking.ConformanceTests;

// Who an operation lets through. The roles are table-derived, so an admin is neither a patient nor an employee.
internal enum AccessClass
{
    Public,
    AnySignedInUser,
    PatientOnly,
    AdminOnly,

    // An admin, or an employee of the clinic named in the route.
    ClinicStaff,
}
