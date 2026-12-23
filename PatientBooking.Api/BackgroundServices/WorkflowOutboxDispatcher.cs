using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Messaging;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.BackgroundServices;

// Relays RabbitMQ OutboxMessage rows. Delivery is at least once: a crash between the broker confirm and the commit
// publishes the row again, and the consumer's inbox drops the duplicate.
public sealed class WorkflowOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IWorkflowCommandPublisher publisher,
    OutboxWakeUp wakeUp,
    NpgsqlDataSource dataSource,
    IOptions<WorkflowMessagingOptions> options,
    TimeProvider clock,
    ILogger<WorkflowOutboxDispatcher> logger
) : BackgroundService
{
    private const int BatchSize = 20;
    private const int PurgeBatchSize = 1000;
    private const string PublishFailedError = "Publish was not confirmed by the broker.";

    private static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int maxPoolSize = new NpgsqlConnectionStringBuilder(dataSource.ConnectionString).MaxPoolSize;
        int workers = WorkflowMessagingOptions.CapWorkers(options.Value.DispatcherWorkers, maxPoolSize);

        return Task.WhenAll([
            RunHeartbeatAsync(stoppingToken),
            .. Enumerable.Range(0, workers).Select(_ => RunWorkerAsync(stoppingToken))
        ]);
    }

    // Finds rows no pulse announced: retries that came due, delayed rows, and rows left by a stopped instance.
    // It sends one pulse per tick, so only one worker touches the database while the outbox is empty.
    private async Task RunHeartbeatAsync(CancellationToken ct)
    {
        DateTimeOffset nextPurge = clock.GetUtcNow();
        using PeriodicTimer timer = new(FallbackInterval, clock);
        do
        {
            wakeUp.NotifyRabbitMq();

            if (clock.GetUtcNow() >= nextPurge)
            {
                await PurgeDispatchedAsync(ct);
                nextPurge = clock.GetUtcNow() + PurgeInterval;
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task RunWorkerAsync(CancellationToken ct)
    {
        await foreach (bool _ in wakeUp.RabbitMqPulses.ReadAllAsync(ct))
        {
            try
            {
                while (await DispatchBatchAsync(ct))
                {
                    // A full batch suggests a backlog, so bring in one more idle worker each time round.
                    wakeUp.NotifyRabbitMq();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.WorkflowOutboxDispatchFailed(ex);
            }
        }
    }

    // True when the batch was full and every row went out, so more rows are probably waiting.
    private async Task<bool> DispatchBatchAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);

        DateTimeOffset now = clock.GetUtcNow();
        List<OutboxMessage> claimed = await db
            .OutboxMessages
            .FromSql(
                $"""
                SELECT * FROM "OutboxMessages"
                WHERE "DispatchedAtUtc" IS NULL
                  AND "Transport" = 'RabbitMq'
                  AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {now})
                ORDER BY "CreatedAtUtc"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """
            )
            .ToListAsync(ct);

        if (claimed.Count == 0)
        {
            return false;
        }

        List<Guid> confirmed = new(claimed.Count);
        foreach (OutboxMessage message in claimed)
        {
            if (!await publisher.PublishAsync(message, ct))
            {
                // Usually the broker is down. The rest stay due now, so they all go out as soon as it returns.
                message.RecordDispatchFailure(
                    PublishFailedError,
                    clock.GetUtcNow() + Backoff(message.DispatchAttempts)
                );
                break;
            }

            confirmed.Add(message.Id);
        }

        if (confirmed.Count > 0)
        {
            DateTimeOffset dispatchedAt = clock.GetUtcNow();
            await db
                .OutboxMessages
                .Where(m => confirmed.Contains(m.Id))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.DispatchedAtUtc, dispatchedAt).SetProperty(
                        m => m.DispatchAttempts,
                        m => m.DispatchAttempts + 1
                    ),
                    ct
                );
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return confirmed.Count == BatchSize;
    }

    private static TimeSpan Backoff(int previousAttempts)
    {
        double seconds = Math.Pow(2, Math.Min(previousAttempts, 10));
        return seconds >= MaxBackoff.TotalSeconds ? MaxBackoff : TimeSpan.FromSeconds(seconds);
    }

    private async Task PurgeDispatchedAsync(CancellationToken ct)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
            DateTimeOffset cutoff = clock.GetUtcNow() - Retention;

            int deleted;
            do
            {
                deleted = await db
                    .OutboxMessages
                    .Where(m => m.DispatchedAtUtc < cutoff)
                    .OrderBy(m => m.DispatchedAtUtc)
                    .Take(PurgeBatchSize)
                    .ExecuteDeleteAsync(ct);
            }
            while (deleted == PurgeBatchSize);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.WorkflowOutboxPurgeFailed(ex);
        }
    }
}
