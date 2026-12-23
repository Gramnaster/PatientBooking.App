using System.Diagnostics;

namespace PatientBooking.Api.Application.Messaging;

public static class WorkflowTelemetry
{
    // ServiceDefaults references no layer, so it registers this source by the same literal name.
    public static readonly ActivitySource Source = new("PatientBooking.Workflows");
}
