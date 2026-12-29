namespace PatientBooking.ConformanceTests;

internal enum Caller
{
    Anonymous,
    Patient,
    ClinicEmployee,

    // The same employee, on a route that names a clinic they do not belong to.
    OtherClinicEmployee,
    Admin,
}
