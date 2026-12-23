using System.ComponentModel.DataAnnotations;

namespace PatientBooking.Api.Common.Models.Config;

public class WorkflowMessagingOptions
{
    // Each worker holds one database connection while busy, so both groups share half the pool at most.
    private const int WorkerGroups = 2;

    [Range(1, 64)]
    public int DispatcherWorkers { get; set; } = 2;

    [Range(1, 64)]
    public int ConsumerConcurrency { get; set; } = 4;

    public static int CapWorkers(int configured, int maxPoolSize) =>
        Math.Min(configured, Math.Max(1, maxPoolSize / (2 * WorkerGroups)));
}
