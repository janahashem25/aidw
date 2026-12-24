using System.Net;
using System.Net.Http.Json;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Aidw.IsolationTests;

/// <summary>No member of one project can change another project's data, and Viewers change nothing.</summary>
[Collection(AidwCollection.Name)]
public sealed class WriteTests(AidwFixture fx)
{
    [Fact]
    public async Task W1_every_write_route_of_another_project_returns_404()
    {
        var before = await RowCountsAsync(fx.B.Id);
        var routes = ProjectRoutes.All(fx.Services).Where(r => r.Method != "GET").ToList();
        Assert.True(routes.Count >= 8, "Expected at least 8 write routes under /api/projects/{projectId}.");

        foreach (var (method, pattern) in routes)
        {
            var url = ProjectRoutes.Fill(pattern, fx.B.Id, fx.B.CompletedTaskId, Guid.NewGuid(), fx.B.Owner.Id);
            var response = await SendAsync(fx.A.Owner.Client, new HttpMethod(method), url);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {url} returned {(int)response.StatusCode}");
        }
        Assert.Equal(before, await RowCountsAsync(fx.B.Id));
    }

    [Fact]
    public async Task W2_approving_with_another_projects_artifact_is_refused()
    {
        var taskA = await fx.CreateTaskAsync(fx.A);
        var taskB = await fx.CreateTaskAsync(fx.B);
        try
        {
            await fx.DriveAsync(fx.A, taskA, s => s == "AwaitingPlanApproval");
            await fx.DriveAsync(fx.B, taskB, s => s == "AwaitingPlanApproval");
            var before = await fx.GetTaskAsync(fx.B, taskB);
            var hashB = before.GetProperty("pendingApproval").GetProperty("artifactHash").GetString()!;

            var wrongArtifact = await fx.ApproveAsync(fx.A.Owner.Client, fx.A.Id, taskA, "Plan", hashB);
            Assert.Equal(HttpStatusCode.Conflict, wrongArtifact.StatusCode);
            var wrongTask = await fx.ApproveAsync(fx.A.Owner.Client, fx.A.Id, taskB, "Plan", hashB);
            Assert.Equal(HttpStatusCode.NotFound, wrongTask.StatusCode);

            var after = await fx.GetTaskAsync(fx.B, taskB);
            Assert.Equal("AwaitingPlanApproval", after.GetProperty("state").GetString());
            Assert.Equal(before.GetProperty("version").GetInt32(), after.GetProperty("version").GetInt32());
        }
        finally
        {
            await fx.CancelAsync(fx.A, taskA);
            await fx.CancelAsync(fx.B, taskB);
        }
    }

    [Fact]
    public async Task W3_ef_refuses_to_save_a_row_of_another_project()
    {
        await using var scope = fx.ProjectScopeFor(fx.A.Id);
        var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
        db.ProjectUsage.Add(new ProjectUsage { ProjectId = new ProjectId(fx.B.Id), Month = new DateOnly(2000, 1, 1) });
        await Assert.ThrowsAsync<ProjectScopeException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task W4_raw_insert_for_another_project_is_rejected()
    {
        await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        await using var asB = await Sql.OpenAsync(fx.AppConnection, fx.B.Id);
        foreach (var table in AidwFixture.ProjectTables)
        {
            // Copy a real row of B, then try to insert it while working as A.
            var row = await Sql.ScalarAsync<string>(asB, $"SELECT row_to_json(t)::text FROM aidw.{table} t WHERE \"ProjectId\" = @b LIMIT 1", ("b", fx.B.Id));
            await Sql.AssertFailsAsync(asA, Sql.PermissionDenied,
                $"INSERT INTO aidw.{table} SELECT * FROM jsonb_populate_record(NULL::aidw.{table}, @row::jsonb)", ("row", row));
        }
    }

    [Fact]
    public async Task W5_raw_update_and_delete_cannot_touch_another_project()
    {
        var before = await RowCountsAsync(fx.B.Id);
        await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        foreach (var table in AidwFixture.ProjectTables)
        {
            await AssertNoEffectAsync(asA, $"UPDATE aidw.{table} SET \"ProjectId\" = \"ProjectId\" WHERE \"ProjectId\" = @b");
            await AssertNoEffectAsync(asA, $"DELETE FROM aidw.{table} WHERE \"ProjectId\" = @b");
        }
        // Moving an own row into another project is also rejected.
        await Sql.AssertFailsAsync(asA, Sql.PermissionDenied,
            "UPDATE aidw.dev_tasks SET \"ProjectId\" = @b WHERE \"ProjectId\" = @a", ("a", fx.A.Id), ("b", fx.B.Id));
        Assert.Equal(before, await RowCountsAsync(fx.B.Id));
    }

    [Fact]
    public async Task W6_composite_foreign_keys_block_cross_project_references()
    {
        await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        await using var asB = await Sql.OpenAsync(fx.AppConnection, fx.B.Id);
        var artifactB = await Sql.ScalarAsync<Guid>(asB, "SELECT \"Id\" FROM aidw.artifacts LIMIT 1");
        var agentRunB = await Sql.ScalarAsync<Guid>(asB, "SELECT \"Id\" FROM aidw.agent_runs LIMIT 1");

        var approval = await Sql.ScalarAsync<string>(asA, "SELECT row_to_json(t)::text FROM aidw.approvals t LIMIT 1");
        await Sql.AssertFailsAsync(asA, Sql.ForeignKeyViolation, """
            INSERT INTO aidw.approvals SELECT * FROM jsonb_populate_record(NULL::aidw.approvals,
                @row::jsonb || jsonb_build_object('Id', gen_random_uuid(), 'IdempotencyKey', gen_random_uuid()::text, 'ArtifactId', @other))
            """, ("row", approval), ("other", artifactB));

        var toolCall = await Sql.ScalarAsync<string>(asA, "SELECT row_to_json(t)::text FROM aidw.tool_calls t LIMIT 1");
        await Sql.AssertFailsAsync(asA, Sql.ForeignKeyViolation, """
            INSERT INTO aidw.tool_calls SELECT * FROM jsonb_populate_record(NULL::aidw.tool_calls,
                @row::jsonb || jsonb_build_object('Id', 900000001, 'AgentRunId', @other))
            """, ("row", toolCall), ("other", agentRunB));
    }

    [Fact]
    public async Task W7_audit_log_cannot_be_changed_or_removed()
    {
        await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        await Sql.AssertFailsAsync(asA, Sql.PermissionDenied, "UPDATE aidw.audit_events SET \"Detail\" = 'x'");
        await Sql.AssertFailsAsync(asA, Sql.PermissionDenied, "DELETE FROM aidw.audit_events");
        await Sql.AssertFailsAsync(asA, Sql.PermissionDenied, "TRUNCATE aidw.audit_events");
    }

    [Fact]
    public async Task W8_a_viewer_cannot_write_anything()
    {
        var project = $"/api/projects/{fx.A.Id}";
        var task = $"{project}/tasks/{fx.A.CompletedTaskId}";
        foreach (var (method, url) in new[]
                 {
                     (HttpMethod.Post, $"{project}/tasks"),
                     (HttpMethod.Post, $"{task}/approvals"),
                     (HttpMethod.Post, $"{task}/cancel"),
                     (HttpMethod.Put, $"{project}/settings"),
                     (HttpMethod.Post, $"{project}/repository"),
                     (HttpMethod.Post, $"{project}/members"),
                     (HttpMethod.Delete, $"{project}/members/{fx.A.Owner.Id}"),
                 })
        {
            var response = await SendAsync(fx.ViewerA.Client, method, url);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {url} returned {(int)response.StatusCode}");
        }
    }

    /// <summary>Sends a write request with a body that passes model binding, so the access check is what answers.</summary>
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url)
    {
        object? body = url.Split('/')[^1] switch
        {
            "tasks" => new { request = "change something" },
            "approvals" => new { gate = "Plan", artifactHash = new string('0', 64), decision = "Approve", migrationReviewed = true },
            "settings" => new ProjectSettings(),
            "repository" => new { installationId = 1, gitHubRepositoryId = 999999, owner = "example", name = "other", defaultBranch = "main", isBenchmarkFixture = false },
            "members" => new { login = "someone", role = "Viewer" },
            _ => null,
        };
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private async Task AssertNoEffectAsync(NpgsqlConnection asA, string sql)
    {
        try
        {
            Assert.True(await Sql.ExecuteAsync(asA, sql, ("b", fx.B.Id)) == 0, $"Changed rows of another project: {sql}");
        }
        catch (PostgresException ex) when (ex.SqlState == Sql.PermissionDenied)
        {
            // The runtime role has no such privilege at all, which is also a pass.
        }
    }

    private async Task<string> RowCountsAsync(Guid projectId)
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection, projectId);
        var counts = new List<string>();
        foreach (var table in AidwFixture.ProjectTables)
            counts.Add($"{table}={await Sql.ScalarAsync<long>(conn, $"SELECT count(*) FROM aidw.{table}")}");
        return string.Join(",", counts);
    }
}
