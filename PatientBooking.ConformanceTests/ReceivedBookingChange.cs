namespace PatientBooking.ConformanceTests;

// StoredStatus is what PostgreSQL showed when the event arrived, so null or an old value means it was early.
internal sealed record ReceivedBookingChange(HubBookingChange Change, string? StoredStatus);
