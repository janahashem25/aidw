using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aidw.IsolationTests;

/// <summary>No member of one project can read another project's data, at any layer.</summary>
[Collection(AidwCollection.Name)]
public sealed class ReadTests(AidwFixture fx)
{
    [Fact]
    public async Task R1_every_get_route_of_another_project_returns_404()
    {
        var artifactId = await FirstArtifactAsync(fx.B);
        var routes = ProjectRoutes.All(fx.Services).Where(r => r.Method == "GET").ToList();
        Assert.True(routes.Count >= 10, "Expected at least 10 GET routes under /api/projects/{projectId}.");

        foreach (var route in routes)
        {
            var url = ProjectRoutes.Fill(route.Pattern, fx.B.Id, fx.B.CompletedTaskId, artifactId, fx.B.Owner.Id);
            var response = await fx.A.Owner.Client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"GET {url} returned {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task R2_ids_of_another_project_do_not_work_under_own_routes()
    {
        var artifactId = await FirstArtifactAsync(fx.B);
        var own = $"/api/projects/{fx.A.Id}/tasks";
        foreach (var url in new[]
                 {
                     $"{own}/{fx.B.CompletedTaskId}",
                     $"{own}/{fx.B.CompletedTaskId}/timeline",
                     $"{own}/{fx.B.CompletedTaskId}/artifacts/{artifactId}",
                     $"{own}/{fx.A.CompletedTaskId}/artifacts/{artifactId}",
                 })
            Assert.Equal(HttpStatusCode.NotFound, (await fx.A.Owner.Client.GetAsync(url)).StatusCode);

        // The list answers with an empty array for an unknown task.
        Assert.Equal("[]", await fx.A.Owner.Client.GetStringAsync($"{own}/{fx.B.CompletedTaskId}/artifacts"));
        var cancel = await fx.A.Owner.Client.PostAsync($"{own}/{fx.B.CompletedTaskId}/cancel", null);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        var remove = await fx.A.Owner.Client.DeleteAsync($"/api/projects/{fx.A.Id}/members/{fx.B.Owner.Id}");
        Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
    }

    [Fact]
    public async Task R3_ef_in_one_project_scope_finds_no_rows_of_another()
    {
        await using var scope = fx.ProjectScopeFor(fx.A.Id);
        var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
        var other = new ProjectId(fx.B.Id);
        var types = OwnedTypes(db);
        Assert.Equal(15, types.Count);

        foreach (var type in types)
        {
            var method = typeof(ReadTests).GetMethod(nameof(CountAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
            var (filtered, unfiltered) = await (Task<(int, int)>)method.Invoke(null, [db, other])!;
            Assert.True(filtered == 0, $"{type.Name}: the query filter let {filtered} rows through");
            // Without the query filter, row-level security must still hide the rows.
            Assert.True(unfiltered == 0, $"{type.Name}: row-level security let {unfiltered} rows through");
        }
        var chains = await db.AuditEvents.AsNoTracking().Select(a => a.ProjectId).Distinct().ToListAsync();
        Assert.Equal(new ProjectId(fx.A.Id), Assert.Single(chains));
    }

    [Fact]
    public async Task R4_ef_without_a_project_scope_throws()
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
        foreach (var query in new Func<Task>[]
                 {
                     () => db.Tasks.ToListAsync(),
                     () => db.Artifacts.ToListAsync(),
                     () => db.ProjectMembers.ToListAsync(),
                 })
        {
            var ex = await Record.ExceptionAsync(query);
            while (ex is not null and not ProjectScopeException) ex = ex.InnerException;
            Assert.IsType<ProjectScopeException>(ex);
        }
    }

    [Fact]
    public async Task R5_raw_sql_in_one_project_finds_no_rows_of_another()
    {
        await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
        await using var asB = await Sql.OpenAsync(fx.AppConnection, fx.B.Id);
        foreach (var table in AidwFixture.ProjectTables)
        {
            var query = $"SELECT count(*) FROM aidw.{table} WHERE \"ProjectId\" = @p";
            Assert.True(await Sql.ScalarAsync<long>(asB, query, ("p", fx.B.Id)) > 0, $"{table}: no seeded rows, the test would prove nothing");
            Assert.True(await Sql.ScalarAsync<long>(asA, query, ("p", fx.B.Id)) == 0, $"{table}: project A sees rows of project B");
        }
    }

    [Fact]
    public async Task R6_raw_sql_with_no_project_finds_nothing()
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection);
        foreach (var table in AidwFixture.ProjectTables)
        {
            // The platform audit chain (no project) is meant to be visible outside a project.
            var filter = table == "audit_events" ? " WHERE \"ProjectId\" IS NOT NULL" : "";
            Assert.True(await Sql.ScalarAsync<long>(conn, $"SELECT count(*) FROM aidw.{table}{filter}") == 0, $"{table}: rows visible with no project");
        }
    }

    private async Task<Guid> FirstArtifactAsync(SeedProject project)
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection, project.Id);
        return await Sql.ScalarAsync<Guid>(conn, "SELECT \"Id\" FROM aidw.artifacts LIMIT 1");
    }

    private static List<Type> OwnedTypes(AidwDbContext db) =>
        db.Model.GetEntityTypes().Select(t => t.ClrType).Where(t => typeof(IProjectOwned).IsAssignableFrom(t)).ToList();

    private static async Task<(int, int)> CountAsync<T>(AidwDbContext db, ProjectId project) where T : class, IProjectOwned =>
        (await db.Set<T>().CountAsync(e => e.ProjectId == project),
         await db.Set<T>().IgnoreQueryFilters().CountAsync(e => e.ProjectId == project));
}

/// <summary>The Api's real route table, so a newly added project route is tested without editing the tests.</summary>
internal static partial class ProjectRoutes
{
    public static IEnumerable<(string Method, string Pattern)> All(IServiceProvider services) =>
        from endpoint in services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        let pattern = endpoint.RoutePattern.RawText!
        where pattern.StartsWith("/api/projects/{projectId", StringComparison.Ordinal)
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
        select (method, pattern);

    public static string Fill(string pattern, Guid project, Guid task, Guid artifact, Guid user)
    {
        var url = Parameter().Replace(pattern, m => m.Groups[1].Value switch
        {
            "projectId" => project.ToString(),
            "taskId" => task.ToString(),
            "artifactId" => artifact.ToString(),
            "userId" => user.ToString(),
            var other => throw new InvalidOperationException($"Add route parameter '{other}' to the isolation tests."),
        });
        return url.TrimEnd('/');
    }

    [GeneratedRegex(@"\{(\w+)(?::[^}]*)?\}")]
    private static partial Regex Parameter();
}
