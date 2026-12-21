using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PatientBooking.Api.Tests.Infrastructure;

// Records the text of every EF Core command, so a test can count how many reached the database.
public sealed class ClinicSqlRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> commands = new();

    public void Reset() => commands.Clear();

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

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default
    )
    {
        commands.Enqueue(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
