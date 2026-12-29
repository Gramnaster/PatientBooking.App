using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Xunit;

namespace PatientBooking.ConformanceTests;

// Raw SQL with positional parameters, so results are checked without any of the API's own code.
internal static class DatabaseQueries
{
    public static async Task<T?> ScalarAsync<T>(
        this NpgsqlDataSource database,
        string sql,
        params object[] parameters
    )
    {
        await using NpgsqlCommand command = CreateCommand(database, sql, parameters);
        object? value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is null or DBNull ? default : (T)value;
    }

    public static Task<long> CountAsync(this NpgsqlDataSource database, string sql, params object[] parameters) =>
        database.ScalarAsync<long>(sql, parameters);

    public static async Task<int> ExecuteAsync(
        this NpgsqlDataSource database,
        string sql,
        params object[] parameters
    )
    {
        await using NpgsqlCommand command = CreateCommand(database, sql, parameters);
        return await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public static Task<int> PatientIdAsync(this NpgsqlDataSource database, string userId) =>
        database.ScalarAsync<int>("""SELECT "Id" FROM "Patients" WHERE "UserId" = $1""", userId);

    [SuppressMessage("Security", "CA2100", Justification = "Test SQL is literal text; values go in parameters.")]
    private static NpgsqlCommand CreateCommand(NpgsqlDataSource database, string sql, object[] parameters)
    {
        NpgsqlCommand command = database.CreateCommand(sql);
        foreach (object parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        return command;
    }
}
