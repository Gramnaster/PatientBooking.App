using Microsoft.Extensions.Options;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Tests.Infrastructure;

// Replays a topic from offset zero, but only for a target listed by the run that created it.
public sealed class ReplayRehearsal(IReadOnlySet<ReplayTarget> allowed)
{
    public async Task ReplayAsync(
        ReplayTarget target,
        NpgsqlDataSource dataSource,
        IClinicOperationsNotifier sink,
        CancellationToken ct
    )
    {
        // Checked first, and against the real connection, so a refused target sees no write at all.
        NpgsqlConnectionStringBuilder actual = new(dataSource.ConnectionString);
        ReplayTarget connected = target with
        {
            DatabaseHost = actual.Host,
            DatabasePort = actual.Port,
            Database = actual.Database,
        };
        if (!allowed.Contains(target) || connected != target)
        {
            throw new InvalidOperationException("The replay target is not on the isolated allowlist.");
        }

        BookingEventStream stream = new(target.BootstrapServers, target.Topic, target.ConsumerGroup);

        // Records that are gone cannot be counted again, so stop while the old state is still intact.
        var held = stream.ReadWatermarks();
        long claims = await CountClaimsAsync(dataSource, target.ConsumerGroup, ct);
        if (held.Any(p => p.Offsets.Low.Value > 0) || held.Sum(p => p.Offsets.High.Value) < claims)
        {
            throw new InvalidOperationException(
                "The topic no longer holds every booking event, so a replay would lose history."
            );
        }

        IOptions<KafkaSettings> settings = Options.Create(
            new KafkaSettings { BootstrapServers = target.BootstrapServers }
        );
        RecordingLogger<ClinicAnalyticsProjectorWorker> log = new();
        using ClinicAnalyticsProjectorWorker worker = new(
            new ClinicMetricsProjectionStore(dataSource, TimeProvider.System),
            new BookingEventTopicProvisioner(settings, TimeProvider.System) { Topic = target.Topic },
            sink,
            settings,
            TimeProvider.System,
            log
        )
        {
            GroupId = target.ConsumerGroup,
        };

        await stream.ResetToStartAsync();
        await worker.StartAsync(ct);
        await BookingEventStream.WaitAsync(stream.IsCaughtUp, ct);
        await worker.StopAsync(ct);
    }

    private static async Task<long> CountClaimsAsync(NpgsqlDataSource dataSource, string group, CancellationToken ct)
    {
        await using NpgsqlCommand command = dataSource.CreateCommand(
            """SELECT count(*) FROM "ProcessedKafkaEvents" WHERE "ConsumerGroup" = @group"""
        );
        command.Parameters.AddWithValue("group", group);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }
}
