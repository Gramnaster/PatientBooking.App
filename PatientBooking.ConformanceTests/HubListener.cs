using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace PatientBooking.ConformanceTests;

// One patient's connection to the clinic hub, keeping every booking event in the order it arrived.
internal sealed class HubListener : IAsyncDisposable
{
    private readonly HubConnection connection;
    private readonly ConcurrentQueue<ReceivedBookingChange> received = new();

    private HubListener(HubConnection connection) => this.connection = connection;

    public IReadOnlyList<ReceivedBookingChange> Received => [.. received];

    public static async Task<HubListener> ConnectAsync(ConformanceFixture fixture, string token)
    {
        HubConnection connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(fixture.BaseAddress, "/hubs/clinic-ops"),
                options =>
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                    options.Headers["X-Forwarded-For"] = fixture.NextClientAddress();
                    options.Headers["X-Forwarded-Proto"] = "https";
                    options.Transports = HttpTransportType.WebSockets;
                }
            )
            .Build();
        HubListener listener = new(connection);

        // No lock is needed: the .NET client awaits each handler before it dispatches the next message.
        connection.On<HubBookingChange>(
            "BookingStateChanged",
            async change =>
            {
                string? stored = await fixture.Database.ScalarAsync<string>(
                    """SELECT "Status" FROM "Bookings" WHERE "Id" = $1""",
                    change.BookingId
                );
                listener.received.Enqueue(new ReceivedBookingChange(change, stored));
            }
        );
        await connection.StartAsync(TestContext.Current.CancellationToken);
        return listener;
    }

    public Task WaitForAsync(int bookingId, string status) =>
        Eventually.TrueAsync(
            () => Task.FromResult(
                received.Any(
                    item => item.Change.BookingId == bookingId &&
                        string.Equals(item.Change.Status, status, StringComparison.Ordinal)
                )
            ),
            $"the hub delivered {status} for booking {bookingId}"
        );

    public ValueTask DisposeAsync() => connection.DisposeAsync();
}
