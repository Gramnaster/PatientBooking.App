using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Infrastructure.Persistence;
using PatientBooking.Api.Realtime.Contracts;

namespace PatientBooking.Api.Realtime;

// Patients receive their own events by user id; staff also join groups chosen from the database.
[Authorize]
[SuppressMessage("Performance", "CA1812", Justification = "Activated by SignalR.")]
internal sealed class ClinicOperationsHub(
    UserConnectionRegistry registry,
    ClinicBoardInvalidationBus bus,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<ClinicOperationsHub> logger
) : Hub<IClinicOperationsClient>
{
    private const string Forbidden = "Forbidden";
    private const string GroupsKey = "groups";

    // Re-reads the board and the caller's access even without a signal, in case a cross-instance one was lost.
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(30);

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier;
        if (userId is null || !registry.TryRegister(userId, Context))
        {
            logger.LogConnectionLimitReached(Context.ConnectionId);
            Context.Abort();
            return;
        }

        try
        {
            if (await LoadAccessAsync(userId, Context.ConnectionAborted) is not { } access)
            {
                logger.LogConnectionRejected(Context.ConnectionId);
                Context.Abort();
                return;
            }

            await ReconcileGroupsAsync(access);
        }
        catch
        {
            // OnDisconnectedAsync does not run when this method throws.
            registry.Unregister(Context.ConnectionId);
            throw;
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Unregister(Context.ConnectionId);
        return Task.CompletedTask;
    }

    public override async Task OnAuthenticationRefreshedAsync()
    {
        try
        {
            if (
                Context.UserIdentifier is not { } userId ||
                await LoadAccessAsync(userId, Context.ConnectionAborted) is not { } access
            )
            {
                Context.Abort();
                return;
            }

            registry.CancelUnauthorizedStreams(Context.ConnectionId, access);
            await ReconcileGroupsAsync(access);
        }
        catch
        {
            // A failed re-check must not leave the connection in groups it may have lost.
            Context.Abort();
            throw;
        }
    }

    public async IAsyncEnumerable<ClinicBoardSnapshotDto> StreamClinicBoard(
        int clinicId,
        DateOnly date,
        [EnumeratorCancellation] CancellationToken ct
    )
    {
        var userId = Context.UserIdentifier ?? throw new HubException(Forbidden);

        // The slot is taken before access is read, so a revoke that lands in between cancels this stream.
        using var slot = registry.TryAcquireStream(Context.ConnectionId, clinicId) ??
            throw new HubException("Too many board streams on this connection.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, Context.ConnectionAborted, slot.Revoked);

        // Subscribed before the first read, so a change during that read still produces another snapshot.
        using var subscription = bus.Subscribe(clinicId, date);

        ChannelReader<bool>? signals = null;
        while (await NextSnapshotAsync(userId, clinicId, date, signals, stop.Token) is { } snapshot)
        {
            yield return snapshot;
            signals = subscription.Signals;
        }

        // A disconnect also cancels the slot, and that is a normal end rather than a refusal.
        if (slot.Revoked.IsCancellationRequested && !Context.ConnectionAborted.IsCancellationRequested)
        {
            throw new HubException(Forbidden);
        }
    }

    // Null when the stream should end.
    private async Task<ClinicBoardSnapshotDto?> NextSnapshotAsync(
        string userId,
        int clinicId,
        DateOnly date,
        ChannelReader<bool>? signals,
        CancellationToken ct
    )
    {
        try
        {
            if (signals is not null)
            {
                await WaitForSignalAsync(signals, ct);
            }

            return await ReadSnapshotAsync(userId, clinicId, date, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task WaitForSignalAsync(ChannelReader<bool> signals, CancellationToken ct)
    {
        using var interval = new CancellationTokenSource(ReconcileInterval, clock);
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct, interval.Token);
        try
        {
            await signals.WaitToReadAsync(wake.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Reconcile interval elapsed.
        }

        while (signals.TryRead(out _))
        {
            // Coalesce everything queued into the one snapshot that follows.
        }

        ct.ThrowIfCancellationRequested();
    }

    // A fresh scope per snapshot: a stream outlives any one DbContext, and access must be read again each time.
    private async Task<ClinicBoardSnapshotDto> ReadSnapshotAsync(
        string userId,
        int clinicId,
        DateOnly date,
        CancellationToken ct
    )
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
        if (
            await ClinicHubAccess.LoadAsync(db, userId, clock.GetUtcNow(), ct) is not { } access ||
            !access.CanView(clinicId)
        )
        {
            throw new HubException(Forbidden);
        }

        var handler = scope.ServiceProvider.GetRequiredService<GetClinicBoardHandler>();
        var outcome = await handler.HandleAsync(clinicId, date, ct);

        // CA1508 misreads each arm of a switch over a C# 15 union as always true; the compiler checks exhaustiveness.
#pragma warning disable CA1508
        return outcome switch
        {
            Success<ClinicBoardDto> board => ToSnapshot(board.Value),
            AppError error => throw new HubException(error.Detail),
        };
#pragma warning restore CA1508
    }

    private async Task<ClinicHubAccess?> LoadAccessAsync(string userId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PatientBookingDbContext>();
        return await ClinicHubAccess.LoadAsync(db, userId, clock.GetUtcNow(), ct);
    }

    private async Task ReconcileGroupsAsync(ClinicHubAccess access)
    {
        // Staff events go to both group kinds, so an admin who is also an employee joins only one.
        HashSet<string> wanted = access.IsAdmin ? [HubGroups.Admins] : [.. access.ClinicIds.Select(HubGroups.Clinic)];

        var joined = Context.Items.TryGetValue(GroupsKey, out var value) && value is HashSet<string> set ? set : [];
        foreach (var group in joined.Except(wanted, StringComparer.Ordinal))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
        }

        foreach (var group in wanted.Except(joined, StringComparer.Ordinal))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
        }

        Context.Items[GroupsKey] = wanted;
    }

    private static ClinicBoardSnapshotDto ToSnapshot(ClinicBoardDto board) =>
        new(
            board.ClinicId,
            board.Date,
            board.OpenTime,
            board.CloseTime,
            [
                .. board.Slots.Select(
                    slot => new ClinicBoardSlotSnapshotDto(
                        slot.BookingId,
                        slot.BookingNumber,
                        slot.Status,
                        slot.AppointmentStartUtc,
                        slot.AppointmentEndUtc,
                        slot.CheckedInAtUtc,
                        slot.ConsultationStartedAtUtc,
                        slot.CompletedAtUtc,
                        slot.QueuePosition
                    )
                ),
            ]
        );
}
