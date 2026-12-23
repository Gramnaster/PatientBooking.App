namespace PatientBooking.Api.Application.Messaging;

public sealed record SlotOpened(int ClinicId, DateTimeOffset SlotStartUtc, DateTimeOffset SlotEndUtc);
