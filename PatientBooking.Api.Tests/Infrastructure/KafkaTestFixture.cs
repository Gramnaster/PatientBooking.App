using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Confluent.Kafka;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.BackgroundServices;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// One single-node KRaft broker and one migrated database for the Kafka collection.
public sealed class KafkaTestFixture : IAsyncLifetime
{
    private static readonly TimeSpan ContainerTimeout = TimeSpan.FromMinutes(2);

    // A fixed host port survives the Stop/Start of an outage test; a Docker-assigned ephemeral port would change.
    private readonly KafkaContainer kafkaContainer = new KafkaBuilder("apache/kafka:4.4.0")
        .WithPortBinding(GetFreeTcpPort(), KafkaBuilder.KafkaPort)
        .Build();
    private readonly PostgreSqlContainer databaseContainer = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
    private NpgsqlDataSource dataSource = null!;

    public NpgsqlDataSource DataSource => dataSource;

    // Not GetBootstrapAddress(): it returns a URI with a scheme and trailing slash.
    public string BootstrapServers =>
        $"{kafkaContainer.Hostname}:{kafkaContainer.GetMappedPublicPort(KafkaBuilder.KafkaPort)}";

    public async ValueTask InitializeAsync()
    {
        using CancellationTokenSource timeout = new(ContainerTimeout);
        await Task.WhenAll(kafkaContainer.StartAsync(timeout.Token), databaseContainer.StartAsync(timeout.Token));
        dataSource = NpgsqlDataSource.Create(databaseContainer.GetConnectionString());
        await using PatientBookingDbContext db = CreateRawDbContext();
        await db.Database.MigrateAsync(timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (dataSource is not null)
        {
            await dataSource.DisposeAsync();
        }

        await kafkaContainer.DisposeAsync();
        await databaseContainer.DisposeAsync();
    }

    public async Task StopBrokerAsync(CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ContainerTimeout);
        await kafkaContainer.StopAsync(timeout.Token);
    }

    public async Task StartBrokerAsync(CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ContainerTimeout);
        await kafkaContainer.StartAsync(timeout.Token);
    }

    public PatientBookingDbContext CreateRawDbContext() => BookingEndpointTestFixture.CreateRawDbContext(dataSource);

    // Another database on the same disposable server. The caller migrates and drops it.
    public NpgsqlDataSource CreateDataSource(string database) =>
        NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(databaseContainer.GetConnectionString()) { Database = database }
        );

    // The production worker registrations over this fixture's containers.
    public ServiceProvider CreateServiceProvider()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(dataSource);
        services.AddDbContext<PatientBookingDbContext>(o => o.UseNpgsql(dataSource));
        services.AddSingleton<IPersonalDataProtector, PassthroughPersonalDataProtector>();
        services.AddSingleton<ILookupProtector, PassthroughLookupProtector>();
        services.Configure<KafkaSettings>(o => o.BootstrapServers = BootstrapServers);
        services.AddSingleton<OutboxWakeUp>();
        services.AddSingleton<IOutboxWakeUp>(sp => sp.GetRequiredService<OutboxWakeUp>());
        services.AddSingleton<BookingEventTopicProvisioner>();
        services.AddSingleton<KafkaOutboxDispatcher>();
        return services.BuildServiceProvider();
    }

    // Everything on the booking topic now, read without a consumer group so no test moves another's offsets.
    public IReadOnlyList<ConsumeResult<string, byte[]>> ReadTopic()
    {
        ConsumerConfig config = new()
        {
            BootstrapServers = BootstrapServers,
            GroupId = $"reader-{Guid.NewGuid():N}",
            EnableAutoCommit = false,
        };
        using IConsumer<string, byte[]> consumer = new ConsumerBuilder<string, byte[]>(config).Build();
        List<ConsumeResult<string, byte[]>> records = [];
        for (int partition = 0; partition < 3; partition++)
        {
            TopicPartition source = new(BookingEventTypes.Topic, partition);
            WatermarkOffsets offsets = consumer.QueryWatermarkOffsets(source, TimeSpan.FromSeconds(30));
            if (offsets.High == offsets.Low)
            {
                continue;
            }

            consumer.Assign(new TopicPartitionOffset(source, offsets.Low));
            long last;
            do
            {
                ConsumeResult<string, byte[]>? record = consumer.Consume(TimeSpan.FromSeconds(30));
                Assert.NotNull(record);
                records.Add(record);
                last = record.Offset.Value;
            }
            while (last < offsets.High.Value - 1);
        }

        return records;
    }

    // Below the ephemeral ranges of Docker (32768) and Windows (49152), so nothing takes the port before Kafka binds it.
    internal static int GetFreeTcpPort()
    {
        while (true)
        {
            int port = RandomNumberGenerator.GetInt32(20000, 32000);
            using TcpListener listener = new(IPAddress.Any, port);
            try
            {
                listener.Start();
                return port;
            }
            catch (SocketException)
            {
                // Taken or reserved, so try another.
            }
        }
    }
}
