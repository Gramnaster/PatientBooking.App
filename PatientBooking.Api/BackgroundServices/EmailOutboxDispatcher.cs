using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Domain;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.BackgroundServices;

// Relays EmailOutboxMessage rows (written transactionally alongside the business operation they
// belong to - see BookingPlacement.EnqueueConfirmationAsync / RegisterHandler.EnqueueConfirmationEmailAsync)
// to RabbitMQ. A row is marked dispatched only once the publish is broker-confirmed; anything else -
// broker down, nack, unroutable - is retried on the next tick. No per-row backoff: at this message
// volume, retrying an undispatched row every 5s while the broker is down isn't a hot loop, and
// tracking per-row backoff is complexity this app doesn't need yet.
public sealed class EmailOutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<EmailOutboxDispatcher> logger
) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(PollInterval, clock);
        do
        {
            try
            {
                // Drain a backlog without waiting for ticks.
                bool drain;
                do
                {
                    drain = await DispatchPendingAsync(stoppingToken);
                }
                while (drain);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.EmailOutboxDispatchLoopFailed(ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // True only when a full batch all left the pending set, so a failing row or broker outage waits for the next tick.
    private async Task<bool> DispatchPendingAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IEmailEventPublisher>();

        List<EmailOutboxMessage> pending = await db
            .EmailOutboxMessages
            .Where(m => m.DispatchedAtUtc == null && m.ExpiredAtUtc == null)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        DateTimeOffset now = clock.GetUtcNow();

        foreach (EmailOutboxMessage message in pending)
        {
            await DispatchMessageAsync(message, publisher, now, ct);
        }

        if (pending.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return pending.Count == BatchSize && pending.TrueForAll(
            m => m.DispatchedAtUtc is not null || m.ExpiredAtUtc is not null
        );
    }

    // Mutates the tracked row only; the caller saves the whole batch once.
    private async Task DispatchMessageAsync(
        EmailOutboxMessage message,
        IEmailEventPublisher publisher,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        EmailEnvelope? evt;
        try
        {
            evt = JsonSerializer.Deserialize<EmailEnvelope>(message.Payload);
        }
        catch (JsonException ex)
        {
            logger.EmailOutboxMessageMalformed(ex, message.Id);
            message.RecordDispatchFailure(ex.Message);
            return;
        }

        if (evt is null)
        {
            message.RecordDispatchFailure("Payload deserialized to null.");
            return;
        }

        // An expired envelope must never be recorded as sent - mark it abandoned instead of
        // publishing, and stop it from being polled again (ExpiredAtUtc joins DispatchedAtUtc in
        // DispatchPendingAsync's WHERE clause).
        if (evt.ExpiresAtUtc is { } expiresAtUtc && expiresAtUtc <= now)
        {
            logger.EmailOutboxMessageExpired(message.Id);
            message.MarkExpired(now);
            return;
        }

        bool published = await publisher.PublishEmailAsync(evt, ct);
        if (published)
        {
            message.MarkDispatched(now);
        }
        else
        {
            message.RecordDispatchFailure("Publish was not confirmed by the broker.");
        }
    }
}
