using System.Text.RegularExpressions;
using Aidw.Domain.Workflow;

namespace Aidw.IsolationTests;

/// <summary>The only cross-project reads are the six scan functions, and they return IDs, states and counts.</summary>
[Collection(AidwCollection.Name)]
public sealed class PlatformScanTests(AidwFixture fx)
{
    [Fact]
    public async Task P1_scan_functions_return_the_right_ids_and_counts()
    {
        var project = await fx.CreateProjectAsync("c");
        var waiting = await fx.CreateTaskAsync(project);
        await fx.DriveAsync(project, waiting, s => s == "AwaitingPlanApproval");
        var active = await fx.CreateTaskAsync(project);
        await fx.DriveAsync(project, active, s => s == "PreparingBaseline");
        var queued = await fx.CreateTaskAsync(project);
        try
        {
            await using var conn = await Sql.OpenAsync(fx.AppConnection);
            var p = ("p", (object)project.Id);

            var queuedIds = await Sql.RowsAsync(conn, "SELECT task_id FROM aidw.queued_tasks(500) WHERE project_id = @p", p);
            Assert.Equal(queued, (Guid)Assert.Single(queuedIds)[0]);

            Assert.Equal(1, await Sql.ScalarAsync<int>(conn, "SELECT active FROM aidw.active_counts() WHERE project_id = @p", p));

            var recover = await Sql.RowsAsync(conn, "SELECT task_id FROM aidw.recover_candidates(now(), 500) WHERE project_id = @p", p);
            Assert.Equal(active, (Guid)Assert.Single(recover)[0]);

            var expired = await Sql.RowsAsync(conn, "SELECT task_id FROM aidw.expired_approvals(now() + interval '30 days', 500) WHERE project_id = @p", p);
            Assert.Equal(waiting, (Guid)Assert.Single(expired)[0]);
            Assert.Empty(await Sql.RowsAsync(conn, "SELECT task_id FROM aidw.expired_approvals(now(), 500) WHERE project_id = @p", p));

            Assert.Equal(2, await Sql.ScalarAsync<int>(conn, "SELECT max_active FROM aidw.project_max_active() WHERE project_id = @p", p));

            var memberships = await Sql.RowsAsync(conn, "SELECT project_id, role FROM aidw.memberships(@u)", ("u", project.Owner.Id));
            var only = Assert.Single(memberships);
            Assert.Equal(project.Id, (Guid)only[0]);
            Assert.Equal("Owner", (string)only[1]);
        }
        finally
        {
            await fx.CancelAsync(project, waiting);
            await fx.CancelAsync(project, active);
            await fx.CancelAsync(project, queued);
        }
    }

    [Fact]
    public async Task P2_the_old_scan_setting_has_no_effect()
    {
        foreach (var project in new Guid?[] { null, fx.A.Id })
        {
            await using var conn = await Sql.OpenAsync(fx.AppConnection, project);
            await Sql.ExecuteAsync(conn, "SELECT set_config('aidw.platform_scan', 'on', false)");
            Assert.Equal(0L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM aidw.dev_tasks WHERE \"ProjectId\" = @b", ("b", fx.B.Id)));
        }
    }

    [Fact]
    public async Task P3_runtime_role_cannot_become_the_platform_role()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, "SET ROLE aidw_platform");
    }

    [Fact]
    public async Task P4_platform_role_cannot_read_content_or_write()
    {
        // aidw_owner is a member of aidw_platform, so it can act as it for this check.
        await using var conn = await Sql.OpenAsync(fx.OwnerConnection);
        await Sql.ExecuteAsync(conn, "SET ROLE aidw_platform");
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, "SELECT * FROM aidw.artifacts");
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, "SELECT * FROM aidw.audit_events");
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, "SELECT \"Request\" FROM aidw.dev_tasks");
        await Sql.AssertFailsAsync(conn, Sql.PermissionDenied, "UPDATE aidw.dev_tasks SET \"State\" = 'Failed'");
    }

    [Fact]
    public async Task P5_limits_are_clamped_search_path_is_fixed_and_state_lists_match_the_domain()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);

        // 501 queued tasks inside a transaction that is rolled back.
        var template = await Sql.ScalarAsync<string>(conn, "SELECT row_to_json(t)::text FROM aidw.dev_tasks t LIMIT 1");
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await Sql.ExecuteAsync(conn, """
                INSERT INTO aidw.dev_tasks
                SELECT r.* FROM generate_series(1, 501) g,
                LATERAL jsonb_populate_record(NULL::aidw.dev_tasks,
                    @row::jsonb || jsonb_build_object('Id', gen_random_uuid(), 'State', 'Queued', 'CreateIdempotencyKey', NULL, 'n', g)) r
                """, ("row", template));
            Assert.Equal(500L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM aidw.queued_tasks(100000)"));
            Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM aidw.queued_tasks(-5)"));
            await tx.RollbackAsync();
        }

        var functions = (await Sql.RowsAsync(conn, """
            SELECT p.proname::text, coalesce(array_to_string(p.proconfig, ';'), ''), p.prosecdef, pg_get_functiondef(p.oid)
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'aidw' AND p.prosecdef
            """)).ToDictionary(r => (string)r[0], r => (Config: (string)r[1], Definition: (string)r[3]));
        Assert.Equal(6, functions.Count);
        Assert.All(functions.Values, f => Assert.Contains("search_path=pg_catalog, pg_temp", f.Config));

        var all = Enum.GetValues<TaskState>();
        var running = all.Where(s => TaskStates.IsActive(s) && s != TaskState.Queued).ToList();
        var states = all.Select(s => s.ToString()).ToHashSet();
        string[] StatesIn(string function) => Regex.Matches(functions[function].Definition, "'(\\w+)'")
            .Select(m => m.Groups[1].Value).Where(states.Contains).Distinct().Order().ToArray();
        string[] Names(IEnumerable<TaskState> list) => list.Select(s => s.ToString()).Order().ToArray();

        Assert.Equal(Names(running), StatesIn("recover_candidates"));
        Assert.Equal(Names(running), StatesIn("active_counts"));
        Assert.Equal(Names(all.Where(TaskStates.IsAwaitingApproval)), StatesIn("expired_approvals"));
        Assert.Equal(Names([TaskState.Queued]), StatesIn("queued_tasks"));
    }
}
