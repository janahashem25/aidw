using System.Data;
using System.Data.Common;
using Aidw.Domain.Projects;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Aidw.Infrastructure.Persistence;

/// <summary>
/// Project isolation layer 4: tells PostgreSQL which project this connection works for.
/// Row-level security policies (Sql/rls.sql) compare every row's ProjectId with this setting.
/// <list type="bullet">
/// <item>On open: the setting is set from the current project scope (empty when there is none, which matches no rows).</item>
/// <item>On close: the setting is cleared before the connection goes back to the pool. If clearing fails, the pool is
/// cleared so that connection is never reused.</item>
/// </list>
/// Only EF Core connections pass through here; raw platform code uses its own pool (see <see cref="PlatformDataSources"/>).
/// </summary>
public sealed class ProjectRlsInterceptor(IProjectScope scope) : DbConnectionInterceptor
{
    private const string SetSql = "SELECT set_config('aidw.project_id', @p, false)";
    private const string ResetSql = "SELECT set_config('aidw.project_id', '', false)";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var cmd = BuildSet(connection);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var cmd = BuildSet(connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public override InterceptionResult ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (connection.State != ConnectionState.Open) return result;
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = ResetSql;
            cmd.ExecuteNonQuery();
        }
        catch
        {
            Discard(connection);
        }
        return result;
    }

    public override async ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (connection.State != ConnectionState.Open) return result;
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = ResetSql;
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            Discard(connection);
        }
        return result;
    }

    private DbCommand BuildSet(DbConnection connection)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = SetSql;
        var p = cmd.CreateParameter();
        p.ParameterName = "p";
        p.Value = scope.HasProject ? scope.Current.ToString() : "";
        cmd.Parameters.Add(p);
        return cmd;
    }

    private static void Discard(DbConnection connection)
    {
        if (connection is NpgsqlConnection npgsql) NpgsqlConnection.ClearPool(npgsql);
    }
}
