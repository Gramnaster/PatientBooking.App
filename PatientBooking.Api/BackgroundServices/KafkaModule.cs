using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.BackgroundServices;

internal static class KafkaModule
{
    private const string ConnectionName = "kafka";

    // Without a broker address nothing is registered: booking events wait in the outbox until one is configured.
    public static IHostApplicationBuilder AddKafka(
        this IHostApplicationBuilder builder,
        bool isBuildTimeOpenApi,
        bool migrateOnly
    )
    {
        string? bootstrapServers = builder.Configuration.GetConnectionString(ConnectionName);
        if (isBuildTimeOpenApi || migrateOnly || string.IsNullOrWhiteSpace(bootstrapServers))
        {
            return builder;
        }

        builder
            .Services
            .AddOptions<KafkaSettings>()
            .BindConfiguration("Kafka")
            .Configure(settings => settings.BootstrapServers = bootstrapServers)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder
            .Services
            .AddOptions<ClinicSlaSettings>()
            .BindConfiguration("ClinicSla")
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddSingleton<BookingEventTopicProvisioner>();
        builder.Services.AddSingleton<ClinicMetricsProjectionStore>();
        builder.Services.AddHostedService<KafkaOutboxDispatcher>();
        builder.Services.AddHostedService<ClinicAnalyticsProjectorWorker>();
        builder.Services.AddHostedService<ClinicSlaMonitorWorker>();

        return builder;
    }
}
