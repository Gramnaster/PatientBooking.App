using System.Globalization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Models.Config;

namespace PatientBooking.Api.Infrastructure.Messaging;

// The relay and the projector both create the topic before using it, so neither depends on the other's start order.
public sealed class BookingEventTopicProvisioner(IOptions<KafkaSettings> settings, TimeProvider clock)
{
    private const int PartitionCount = 3;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(13);

    // Only isolated tests and replay rehearsals change it.
    public string Topic { get; init; } = BookingEventTypes.Topic;

    // Does not change a topic that already exists.
    public async Task EnsureAsync(CancellationToken ct)
    {
        TopicSpecification topic = new()
        {
            Name = Topic,
            NumPartitions = PartitionCount,
            ReplicationFactor = 1,
            Configs = BuildTopicConfig(settings.Value),
        };
        AdminClientConfig config = new() { BootstrapServers = settings.Value.BootstrapServers };

        // The caller logs the failure, so librdkafka does not also write to stderr.
        using IAdminClient admin = new AdminClientBuilder(config)
            .SetLogHandler(static (_, _) =>
            { })
            .Build();
        try
        {
            // The admin API takes no token, so WaitAsync adds cancellation on top of the request timeouts.
            await admin.CreateTopicsAsync(
                [topic],
                new CreateTopicsOptions { RequestTimeout = RequestTimeout, OperationTimeout = RequestTimeout }
            ).WaitAsync(WaitTimeout, clock, ct);
        }
        catch (CreateTopicsException ex) when (ex.Results.TrueForAll(IsPresent))
        {
            // Another worker or instance created it first.
        }
    }

    private static bool IsPresent(CreateTopicReport report) =>
        report.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists;

    private static Dictionary<string, string> BuildTopicConfig(KafkaSettings settings)
    {
        Dictionary<string, string> config = new(StringComparer.Ordinal) { ["cleanup.policy"] = "delete" };
        if (settings.RetentionMs is { } retentionMs)
        {
            config["retention.ms"] = retentionMs.ToString(CultureInfo.InvariantCulture);
        }

        if (settings.RetentionBytes is { } retentionBytes)
        {
            config["retention.bytes"] = retentionBytes.ToString(CultureInfo.InvariantCulture);
        }

        return config;
    }
}
