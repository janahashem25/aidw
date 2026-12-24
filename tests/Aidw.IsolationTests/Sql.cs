using Npgsql;

namespace Aidw.IsolationTests;

/// <summary>Raw SQL, bypassing EF Core. Connections are not pooled, so nothing carries over between tests.</summary>
internal static class Sql
{
    public static async Task<NpgsqlConnection> OpenAsync(string connectionString, Guid? project = null)
    {
        var csb = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, NoResetOnClose = false };
        var conn = new NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync();
        if (project is { } id)
            await ExecuteAsync(conn, "SELECT set_config('aidw.project_id', @p, false)", ("p", id.ToString()));
        return conn;
    }

    public static async Task<int> ExecuteAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = Command(conn, sql, args);
        return await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = Command(conn, sql, args);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    public static async Task<List<object[]>> RowsAsync(NpgsqlConnection conn, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = Command(conn, sql, args);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<object[]>();
        while (await reader.ReadAsync())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows.Add(values);
        }
        return rows;
    }

    /// <summary>Asserts that the statement fails with the given PostgreSQL error code.</summary>
    public static async Task AssertFailsAsync(NpgsqlConnection conn, string sqlState, string sql, params (string Name, object Value)[] args)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(conn, sql, args));
        Assert.True(ex.SqlState == sqlState, $"Expected {sqlState} for: {sql}\nGot {ex.SqlState}: {ex.MessageText}");
    }

    public const string PermissionDenied = "42501"; // also raised for row-level security violations
    public const string ForeignKeyViolation = "23503";

    private static NpgsqlCommand Command(NpgsqlConnection conn, string sql, (string Name, object Value)[] args)
    {
        var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }
}
