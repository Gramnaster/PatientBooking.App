namespace PatientBooking.Api.Domain;

// One day's hours: both times null means closed all day.
public sealed record OperatingWindow(DayOfWeek DayOfWeek, TimeOnly? OpenTime, TimeOnly? CloseTime);
