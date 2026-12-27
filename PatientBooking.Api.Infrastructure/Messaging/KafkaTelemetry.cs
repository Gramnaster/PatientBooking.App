using System.Diagnostics;

namespace PatientBooking.Api.Infrastructure.Messaging;

public static class KafkaTelemetry
{
    // ServiceDefaults references no layer, so it registers this source by the same literal name.
    public static readonly ActivitySource Source = new("PatientBooking.Kafka");
}
