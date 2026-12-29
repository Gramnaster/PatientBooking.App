using System.Net;
using System.Net.Sockets;

namespace PatientBooking.ConformanceTests;

// The API's only route out, dropping every connection at once. Windows refuses a closed port too slowly for that.
public sealed class DeadEndProxy : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stopping = new();
    private readonly Task dropping;

    public DeadEndProxy()
    {
        listener.Start();
        Address = $"http://{listener.LocalEndpoint}";
        dropping = DropConnectionsAsync(stopping.Token);
    }

    public string Address { get; }

    public async ValueTask DisposeAsync()
    {
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        await stopping.CancelAsync();
        await dropping;
        listener.Dispose();
        stopping.Dispose();
    }

    private async Task DropConnectionsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using Socket connection = await listener.AcceptSocketAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // The caller reset the connection before it was accepted, which is as good as dropping it.
            }
        }
    }
}
