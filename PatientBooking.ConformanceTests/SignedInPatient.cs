namespace PatientBooking.ConformanceTests;

internal sealed record SignedInPatient(string Email, string Password, string UserId, string Token, string RefreshToken);
