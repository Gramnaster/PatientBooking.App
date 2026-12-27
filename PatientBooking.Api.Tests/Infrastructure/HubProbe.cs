using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using PatientBooking.Api.Realtime;
using PatientBooking.Api.Realtime.Contracts;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// A hub connection that keeps every server event in arrival order and signals when it closes.
public sealed class HubProbe : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Channel<object> events = Channel.CreateUnbounded<object>();
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public HubProbe(HubConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connection = connection;
        connection.On<BookingStateChangedEvent>(nameof(IClinicOperationsClient.BookingStateChanged), Capture);
        connection.On<QueuePositionUpdatedEvent>(nameof(IClinicOperationsClient.QueuePositionUpdated), Capture);
        connection.On<ClinicBoardUpdatedEvent>(nameof(IClinicOperationsClient.ClinicBoardUpdated), Capture);
        connection.On<WaitlistOfferReceivedEvent>(nameof(IClinicOperationsClient.WaitlistOfferReceived), Capture);
        connection.On<ClinicKpiTickDto>(nameof(IClinicOperationsClient.ClinicKpiTick), Capture);
        connection.On<ClinicSlaAlertDto>(nameof(IClinicOperationsClient.ClinicSlaAlert), Capture);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
    }

    public HubConnection Connection { get; }

    public Task Closed => closed.Task;

    public static async Task<HubProbe> StartAsync(IHubConnectionBuilder builder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(builder);
        HubProbe probe = new(builder.Build());
        try
        {
            await probe.Connection.StartAsync(ct);
            await AwaitConnectedAsync(probe.Connection, ct);
        }
        catch
        {
            await probe.DisposeAsync();
            throw;
        }

        return probe;
    }

    // The hub reads invocations only after OnConnectedAsync, so any answer proves the groups are joined.
    public static async Task AwaitConnectedAsync(HubConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("RoundTrip", ct));
    }

    // A closed connection leaves the per-user cap a moment later, so a refusal is retried until the deadline.
    public static async Task<HubProbe> StartWhenAcceptedAsync(Func<IHubConnectionBuilder> builder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(builder);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Timeout);
        while (true)
        {
            HubProbe probe = new(builder().Build());
            Exception? refused = await Record.ExceptionAsync(async () =>
            {
                await probe.Connection.StartAsync(deadline.Token);
                await AwaitConnectedAsync(probe.Connection, deadline.Token);
            });
            if (refused is null)
            {
                return probe;
            }

            await probe.DisposeAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
        }
    }

    public static async Task<T> ReadNextAsync<T>(ChannelReader<T> stream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Timeout);
        Assert.True(await stream.WaitToReadAsync(deadline.Token), "The stream ended without another item.");
        Assert.True(stream.TryRead(out T? item));
        return item;
    }

    // Returns when the stream completes, and throws what the server ended it with.
    public static async Task DrainAsync<T>(ChannelReader<T> stream, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Timeout);
        while (await stream.WaitToReadAsync(deadline.Token))
        {
            while (stream.TryRead(out _))
            {
                // Only the end of the stream matters.
            }
        }
    }

    public async Task<(ChannelReader<ClinicBoardSnapshotDto> Stream, ClinicBoardSnapshotDto First)> WatchBoardAsync(
        int clinicId,
        DateOnly date,
        CancellationToken ct
    )
    {
        ChannelReader<ClinicBoardSnapshotDto> stream = await Connection.StreamAsChannelAsync<ClinicBoardSnapshotDto>(
            "StreamClinicBoard",
            clinicId,
            date,
            ct
        );
        return (stream, await ReadNextAsync(stream, ct));
    }

    // Every event up to and including the first that matches.
    public async Task<IReadOnlyList<object>> ReadUntilAsync(
        Func<object, bool> marker,
        TimeSpan wait,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(marker);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(wait);
        List<object> seen = [];
        do
        {
            seen.Add(await events.Reader.ReadAsync(deadline.Token));
        }
        while (!marker(seen[^1]));

        return seen;
    }

    // The booking's state change and everything that arrived before it.
    public Task<IReadOnlyList<object>> ReadUntilBookingAsync(int bookingId, CancellationToken ct) =>
        ReadUntilAsync(item => item is BookingStateChangedEvent changed && changed.BookingId == bookingId, Timeout, ct);

    public async Task<T> NextAsync<T>(Func<T, bool> match, CancellationToken ct) =>
        (T)(await ReadUntilAsync(item => item is T typed && match(typed), Timeout, ct))[^1];

    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync();
        events.Writer.TryComplete();
    }

    private void Capture(object message) => events.Writer.TryWrite(message);
}
