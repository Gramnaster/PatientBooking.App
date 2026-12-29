using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Npgsql;
using Xunit;

namespace PatientBooking.ConformanceTests;

// A trigger on an advisory lock: while closed, matching writes stop inside PostgreSQL, after their reads.
internal sealed class RaceGate : IAsyncDisposable
{
    private static long lastKey = 727_000;

    private readonly NpgsqlDataSource database;
    private readonly NpgsqlConnection holder;
    private readonly string table;
    private readonly string name;
    private readonly long key;

    private RaceGate(NpgsqlDataSource database, NpgsqlConnection holder, string table, long key)
    {
        this.database = database;
        this.holder = holder;
        this.table = table;
        this.key = key;
        name = string.Create(CultureInfo.InvariantCulture, $"conformance_gate_{key}");
    }

    // Stops a statement before it locks any row.
    public static Task<RaceGate> BeforeStatementAsync(ConformanceFixture fixture, string operation, string table) =>
        CreateAsync(fixture, table, "TRIGGER", $"BEFORE {operation}", "FOR EACH STATEMENT", "NULL");

    // Stops only the rows that meet the condition.
    public static Task<RaceGate> BeforeRowAsync(
        ConformanceFixture fixture,
        string operation,
        string table,
        string condition
    ) => CreateAsync(fixture, table, "TRIGGER", $"BEFORE {operation}", $"FOR EACH ROW WHEN ({condition})", "NEW");

    // Stops the commit itself, after every statement of the transaction has run.
    public static Task<RaceGate> AtCommitAsync(
        ConformanceFixture fixture,
        string operation,
        string table,
        string condition
    ) =>
        CreateAsync(
            fixture,
            table,
            "CONSTRAINT TRIGGER",
            $"AFTER {operation}",
            $"DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN ({condition})",
            "NULL"
        );

    public Task CloseAsync() => LockAsync("pg_advisory_lock");

    public Task OpenAsync() => LockAsync("pg_advisory_unlock");

    // Waits until that many backends are stopped at the gate, and fails at once if a racer gets past it.
    public async Task<int[]> WaitUntilHeldAsync(int count, IReadOnlyCollection<Task<Reply>> racers)
    {
        int[] held = [];
        await Eventually.TrueAsync(
            async () =>
            {
                if (racers.FirstOrDefault(racer => racer.IsCompleted) is { } early)
                {
                    Assert.Fail($"A racer finished while the gate on {table} was closed: {await early}");
                }

                held = await BlockedByAsync(holder.ProcessID);
                return held.Length >= count;
            },
            $"{count} writes to {table} are held"
        );
        return held;
    }

    public async Task WaitUntilHeldAsync(int count) => await WaitUntilHeldAsync(count, []);

    // The backends that are waiting for something this one holds.
    public async Task<int[]> BlockedByAsync(int processId) =>
        await database.ScalarAsync<int[]>(
            "SELECT COALESCE(array_agg(pid), '{}') FROM pg_stat_activity WHERE $1 = ANY(pg_blocking_pids(pid))",
            processId
        ) ?? [];

    // Closing the unpooled holder frees its lock even when it is broken, so held writers never stay stuck.
    [SuppressMessage("Security", "CA2100", Justification = "Test DDL built from constants and database ids.")]
    public async ValueTask DisposeAsync()
    {
        try
        {
            await holder.DisposeAsync();
        }
        finally
        {
            await using NpgsqlCommand drop = database.CreateCommand(
                $"""DROP TRIGGER IF EXISTS {name} ON "{table}"; DROP FUNCTION IF EXISTS {name}()"""
            );
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task<RaceGate> CreateAsync(
        ConformanceFixture fixture,
        string table,
        string kind,
        string timing,
        string scope,
        string result
    )
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        NpgsqlConnection holder = await fixture.LockHolders.OpenConnectionAsync(ct);
        RaceGate gate = new(fixture.Database, holder, table, Interlocked.Increment(ref lastKey));
        try
        {
            // Shared, so every held writer leaves together when the exclusive holder lets go.
            await gate.ExecuteOnHolderAsync(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"""
                    CREATE FUNCTION {gate.name}() RETURNS trigger LANGUAGE plpgsql AS $gate$
                    BEGIN
                        PERFORM pg_advisory_xact_lock_shared({gate.key});
                        RETURN {result};
                    END $gate$;
                    CREATE {kind} {gate.name} {timing} ON "{table}" {scope} EXECUTE FUNCTION {gate.name}()
                    """
                ),
                ct
            );
            return gate;
        }
        catch
        {
            await gate.DisposeAsync();
            throw;
        }
    }

    [SuppressMessage("Security", "CA2100", Justification = "Test DDL built from constants and database ids.")]
    private async Task ExecuteOnHolderAsync(string sql, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(sql, holder);
        await command.ExecuteNonQueryAsync(ct);
    }

    private Task LockAsync(string function) =>
        ExecuteOnHolderAsync(
            string.Create(CultureInfo.InvariantCulture, $"SELECT {function}({key})"),
            TestContext.Current.CancellationToken
        );
}
