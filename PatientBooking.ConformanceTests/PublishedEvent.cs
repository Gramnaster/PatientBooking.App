namespace PatientBooking.ConformanceTests;

// The two fields of a Kafka booking event the race tests count by.
internal sealed record PublishedEvent(int BookingId, string EventType);
