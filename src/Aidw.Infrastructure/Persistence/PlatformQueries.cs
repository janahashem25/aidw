using Aidw.Domain.Capacity;
using Aidw.Domain.Projects;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Aidw.Infrastructure.Persistence;

/// <summary>
/// The only code that reads across projects. It calls the SECURITY DEFINER functions in Sql/functions.sql,
/// which return IDs, states and counts only. The runtime role has no other cross-project read path.
/// Uses the platform connection pool, which never carries a project setting.
/// </summary>
public sealed class PlatformQueries([FromKeyedServices(PlatformDataSources.PlatformKey)] NpgsqlDataSource dataSource)
{
    /// <summary>Active tasks whose lease expired: their worker died. Returned as (project, task) so each is resumed in its own scope.</summary>
    public Task<IReadOnlyList<(ProjectId Project, Guid Task)>> RecoverCandidatesAsync(DateTimeOffset now, CancellationToken ct) =>
        QueryAsync(
            "SELECT project_id, task_id FROM aidw.recover_candidates(@now, 200)",
            cmd => cmd.Parameters.AddWithValue("now", now),
            r => (new ProjectId(r.GetGuid(0)), r.GetGuid(1)),
            ct);

    /// <summary>Tasks waiting in an approval state longer than their project's expiry.</summary>
    public Task<IReadOnlyList<(ProjectId Project, Guid Task)>> ExpiredApprovalsAsync(DateTimeOffset now, CancellationToken ct) =>
        QueryAsync(
            "SELECT project_id, task_id FROM aidw.expired_approvals(@now, 200)",
            cmd => cmd.Parameters.AddWithValue("now", now),
            r => (new ProjectId(r.GetGuid(0)), r.GetGuid(1)),
            ct);

    public Task<IReadOnlyList<QueuedTask>> QueuedTasksAsync(CancellationToken ct) =>
        QueryAsync(
            "SELECT task_id, project_id, queued_at FROM aidw.queued_tasks(500)",
            _ => { },
            r => new QueuedTask(r.GetGuid(0), new ProjectId(r.GetGuid(1)), r.GetFieldValue<DateTimeOffset>(2)),
            ct);

    public async Task<ActiveCounts> ActiveCountsAsync(CancellationToken ct)
    {
        var rows = await QueryAsync(
            "SELECT project_id, active FROM aidw.active_counts()",
            _ => { },
            r => (Project: new ProjectId(r.GetGuid(0)), Count: r.GetInt32(1)),
            ct);
        return new ActiveCounts(rows.Sum(x => x.Count), rows.ToDictionary(x => x.Project, x => x.Count));
    }

    /// <summary>MaxActiveWorkflows per project, for the admission scheduler.</summary>
    public async Task<IReadOnlyDictionary<ProjectId, int>> ProjectMaxActiveAsync(CancellationToken ct)
    {
        var rows = await QueryAsync(
            "SELECT project_id, max_active FROM aidw.project_max_active()",
            _ => { },
            r => (Project: new ProjectId(r.GetGuid(0)), Max: r.GetInt32(1)),
            ct);
        return rows.ToDictionary(x => x.Project, x => x.Max);
    }

    /// <summary>The projects a user belongs to, with their role. Always called with the signed-in user's own ID.</summary>
    public Task<IReadOnlyList<(ProjectId Project, string Key, string Name, string Status, string Role)>> MembershipsAsync(Guid userId, CancellationToken ct) =>
        QueryAsync(
            "SELECT project_id, key, name, status, role FROM aidw.memberships(@u)",
            cmd => cmd.Parameters.AddWithValue("u", userId),
            r => (new ProjectId(r.GetGuid(0)), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            ct);

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Action<NpgsqlCommand> bind, Func<NpgsqlDataReader, T> map, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        bind(cmd);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct)) list.Add(map(reader));
        return list;
    }
}
