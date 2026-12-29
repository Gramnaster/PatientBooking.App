namespace PatientBooking.ConformanceTests;

// The signed-in roles the suite acts as. The employee belongs to ClinicId and never to OtherClinicId.
public sealed record ConformanceActors(
    string AdminToken,
    string PatientToken,
    string OtherPatientToken,
    string EmployeeToken,
    int ClinicId,
    int OtherClinicId
);
