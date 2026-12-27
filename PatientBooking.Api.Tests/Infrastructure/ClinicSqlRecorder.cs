using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PatientBooking.Api.Tests.Infrastructure;

// Records the text of every EF Core command, so a test can count how many reached the database.
public sealed class ClinicSqlRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> commands = new();
    private int cancelledWhileHeld;

    // While set, every asynchronous command waits here after it is counted, until the task completes or its caller cancels.
    public Task? Hold { get; set; }

    public int CancelledWhileHeld => Volatile.Read(ref cancelledWhileHeld);

    public void Reset()
    {
        commands.Clear();
        Volatile.Write(ref cancelledWhileHeld, 0);
    }

    // Reads that selected from the Clinics table (the clinic factory queries), excluding writes and Identity reads.
    public int CountClinicSelects() =>
        commands.Count(text => text.Contains("FROM \"Clinics\"", StringComparison.Ordinal));

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result
    )
    {
        commands.Enqueue(command.CommandText);
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default
    )
    {
        commands.Enqueue(command.CommandText);
        if (Hold is { } hold)
        {
            try
            {
                await hold.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelledWhileHeld);
                throw;
            }
        }

        return result;
    }
}
