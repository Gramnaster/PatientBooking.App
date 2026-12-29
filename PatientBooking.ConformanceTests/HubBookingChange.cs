namespace PatientBooking.ConformanceTests;

// The BookingStateChanged event as docs/realtime.md gives it, without the fields no test reads.
public sealed record HubBookingChange(int ClinicId, int BookingId, string Status);
