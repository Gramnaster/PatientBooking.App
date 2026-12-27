namespace PatientBooking.Api.Tests.Infrastructure;

public sealed record ReplayTarget(
    string BootstrapServers,
    string Topic,
    string ConsumerGroup,
    string? DatabaseHost,
    int DatabasePort,
    string? Database
);
