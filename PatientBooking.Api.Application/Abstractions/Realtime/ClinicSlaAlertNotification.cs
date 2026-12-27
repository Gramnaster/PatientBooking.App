namespace PatientBooking.Api.Application.Abstractions.Realtime;

// ClinicId and WindowEndUtc identify one alert, so a repeated delivery is recognizable.
public sealed record ClinicSlaAlertNotification(
    int ClinicId,
    double AverageWaitSeconds,
    double ThresholdSeconds,
    int WaitSampleCount,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset WindowEndUtc
);
