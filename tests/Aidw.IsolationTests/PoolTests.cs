using System.Net.Http.Json;
using System.Text.Json;
using Aidw.Infrastructure;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Aidw.IsolationTests;

/// <summary>Pooled connections never carry one project's setting to another caller.</summary>
[Collection(AidwCollection.Name)]
public sealed class PoolTests(AidwFixture fx)
{
    private const string CurrentProject = "SELECT coalesce(current_setting('aidw.project_id', true), '')";

    [Fact]
    public async Task L1_parallel_requests_for_two_projects_never_mix()
    {
        var requests = Enumerable.Range(0, 200).Select(async i =>
        {
            var project = i % 2 == 0 ? fx.A : fx.B;
            var tasks = await project.Owner.Client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/tasks");
            Assert.NotEqual(0, tasks.GetArrayLength());
            Assert.All(tasks.EnumerateArray(), t => Assert.Equal(project.Id, t.GetProperty("projectId").GetGuid()));
        });
        await Task.WhenAll(requests);
    }

    [Fact]
    public async Task L2_a_closed_ef_connection_returns_to_the_pool_without_a_project()
    {
        int backend;
        await using (var scope = fx.ProjectScopeFor(fx.A.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
            await db.Database.OpenConnectionAsync();
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            Assert.Equal(fx.A.Id.ToString(), await Sql.ScalarAsync<string>(conn, CurrentProject));
            backend = conn.ProcessID;
            await db.Database.CloseConnectionAsync();
        }

        // Take connections from the same pool until the one EF used comes back.
        var pool = fx.Services.GetRequiredService<NpgsqlDataSource>();
        var held = new List<NpgsqlConnection>();
        var poolSize = new NpgsqlConnectionStringBuilder(pool.ConnectionString).MaxPoolSize;
        try
        {
            while (held.Count < poolSize && held.All(c => c.ProcessID != backend))
            {
                var conn = await pool.OpenConnectionAsync();
                held.Add(conn);
                Assert.Equal("", await Sql.ScalarAsync<string>(conn, CurrentProject));
            }
            Assert.Contains(held, c => c.ProcessID == backend);
        }
        finally
        {
            foreach (var c in held) await c.DisposeAsync();
        }
    }

    [Fact]
    public async Task L3_the_platform_pool_never_sees_a_project()
    {
        await fx.A.Owner.Client.GetAsync($"/api/projects/{fx.A.Id}/tasks");
        await fx.RunAdmissionAsync();

        var pool = fx.Services.GetRequiredKeyedService<NpgsqlDataSource>(PlatformDataSources.PlatformKey);
        var held = new List<NpgsqlConnection>();
        // Leave room for the event relay, which keeps one platform connection open.
        var count = new NpgsqlConnectionStringBuilder(pool.ConnectionString).MaxPoolSize - 2;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var conn = await pool.OpenConnectionAsync();
                held.Add(conn);
                Assert.Equal("", await Sql.ScalarAsync<string>(conn, CurrentProject));
                Assert.Equal(0L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM aidw.dev_tasks"));
            }
        }
        finally
        {
            foreach (var c in held) await c.DisposeAsync();
        }
    }
}
