using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aidw.Api.Auth;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Jobs;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

// One database and one host are shared by all tests, so tests never run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Aidw.IsolationTests;

[CollectionDefinition(Name)]
public sealed class AidwCollection : ICollectionFixture<AidwFixture>
{
    public const string Name = "aidw";
}

/// <summary>A signed-in user: an HTTP client that sends the user's cookie.</summary>
public sealed record TestUser(Guid Id, string Login, HttpClient Client, string Cookie);

/// <summary>A seeded project with its Owner and one task that ran to completion.</summary>
public sealed record SeedProject(Guid Id, string Key, TestUser Owner, Guid CompletedTaskId);

/// <summary>Records what would have been enqueued, so tests run jobs themselves, one at a time.</summary>
public sealed class RecordingScheduler : IWorkflowScheduler
{
    public ConcurrentQueue<(Guid Project, Guid Task)> Steps { get; } = new();
    public void EnqueueStep(ProjectId project, Guid taskId) => Steps.Enqueue((project.Value, taskId));
    public void EnqueueAdmission() { }
}

internal sealed class ApiFactory(string appConnection) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Aidw", appConnection);
        builder.UseSetting("Auth:EnableDevLogin", "true");
        builder.UseSetting("Security:StartupCheck", "Enforce");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IWorkflowScheduler>();
            services.AddSingleton<RecordingScheduler>();
            services.AddSingleton<IWorkflowScheduler>(sp => sp.GetRequiredService<RecordingScheduler>());
        });
    }
}

public sealed class AidwFixture : IAsyncLifetime
{
    private const string TestDatabase = "aidw_sec_test";
    private const string OwnerVariable = "AIDW_TEST_OWNER_CONNECTION";
    private const string AppVariable = "AIDW_TEST_APP_CONNECTION";

    /// <summary>Every table that carries a ProjectId.</summary>
    public static readonly string[] ProjectTables =
    [
        "project_members", "project_settings", "project_usage", "repositories", "repo_snapshots",
        "dev_tasks", "task_transitions", "step_results", "artifacts", "approvals",
        "agent_runs", "tool_calls", "sandbox_runs", "test_results", "review_findings", "audit_events",
    ];

    private ApiFactory? _factory;
    private string _runId = Guid.NewGuid().ToString("N")[..6];
    private long _repositoryId = 1000;

    public string OwnerConnection { get; private set; } = "";
    public string AppConnection { get; private set; } = "";
    public WebApplicationFactory<Program> Factory => _factory!;
    public IServiceProvider Services => _factory!.Services;
    public RecordingScheduler Scheduler => Services.GetRequiredService<RecordingScheduler>();

    public TestUser ViewerA { get; private set; } = null!;
    public SeedProject A { get; private set; } = null!;
    public SeedProject B { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        OwnerConnection = Required(OwnerVariable);
        // "No Reset On Close" stops Npgsql from clearing session settings itself, so the pool tests
        // prove that AIDW clears the project setting. It also makes any leak visible to every other test.
        AppConnection = new NpgsqlConnectionStringBuilder(Required(AppVariable)) { NoResetOnClose = true }.ConnectionString;
        Environment.SetEnvironmentVariable(AuthSetup.DevLoginVariable, "1");

        await ResetDatabaseAsync();
        await DatabaseInitializer.MigrateAsync(OwnerConnection, NullLogger.Instance);

        _factory = new ApiFactory(AppConnection);
        _ = _factory.Server; // start the host; the security startup check runs here

        var actual = await Services.GetRequiredService<NpgsqlDataSource>()
            .CreateCommand("SELECT current_database()").ExecuteScalarAsync();
        if ((string?)actual != TestDatabase)
            throw new InvalidOperationException($"The Api under test connected to '{actual}', not {TestDatabase}.");

        await WaitForEventRelayAsync();

        A = await CreateProjectAsync("a");
        B = await CreateProjectAsync("b");
        ViewerA = await SignInAsync("viewer-a");
        await AddMemberAsync(A, ViewerA, ProjectRole.Viewer);
        await AddRemainingRowsAsync(A);
        await AddRemainingRowsAsync(B);
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
    }

    private static string Required(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Set {variable} to a connection string for the {TestDatabase} database (see README).");
        // Safety: the fixture drops the aidw schema, so it accepts exactly one database name.
        var database = new NpgsqlConnectionStringBuilder(value).Database;
        if (database != TestDatabase)
            throw new InvalidOperationException($"{variable} points to database '{database}'. The isolation tests only run against {TestDatabase}.");
        return value;
    }

    /// <summary>Empties the test database so every run starts from the same state.</summary>
    private async Task ResetDatabaseAsync()
    {
        await using var conn = await Sql.OpenAsync(OwnerConnection);
        if (conn.Database != TestDatabase) throw new InvalidOperationException("Refusing to reset " + conn.Database);
        await Sql.ExecuteAsync(conn, "DROP SCHEMA IF EXISTS aidw CASCADE");
        await Sql.ExecuteAsync(conn, "CREATE SCHEMA aidw AUTHORIZATION aidw_owner");
    }

    private async Task WaitForEventRelayAsync()
    {
        await using var conn = await Sql.OpenAsync(AppConnection);
        for (var i = 0; i < 100; i++)
        {
            var listening = await Sql.ScalarAsync<long>(conn,
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND usename = current_user AND query ILIKE 'LISTEN aidw_events%'");
            if (listening > 0) return;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("The event relay did not start listening.");
    }

    // ---- Users and projects ----

    /// <summary>Signs in through dev login. Dev login always creates an Admin, so members are downgraded afterwards.</summary>
    public async Task<TestUser> SignInAsync(string name, bool member = true)
    {
        var login = $"{name}-{_runId}-{Guid.NewGuid().ToString("N")[..4]}";
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/auth/dev-login", new { login });
        response.EnsureSuccessStatusCode();
        var cookie = string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var user = new TestUser(id, login, client, cookie);
        if (member) await MakePlatformMemberAsync(user);
        return user;
    }

    private async Task MakePlatformMemberAsync(TestUser user)
    {
        await using var conn = await Sql.OpenAsync(AppConnection);
        await Sql.ExecuteAsync(conn, "UPDATE aidw.users SET \"PlatformRole\" = 'Member' WHERE \"Id\" = @id", ("id", user.Id));
    }

    /// <summary>A project with a repository, an Owner who is not a platform Admin, and one completed task.</summary>
    public async Task<SeedProject> CreateProjectAsync(string name)
    {
        var owner = await SignInAsync("owner-" + name, member: false);
        var key = $"{name}-{_runId}-{Guid.NewGuid().ToString("N")[..4]}";
        var created = await owner.Client.PostAsJsonAsync("/api/projects", new { key, name = "Project " + key });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectId").GetGuid();
        await MakePlatformMemberAsync(owner);

        var repositoryId = Interlocked.Increment(ref _repositoryId);
        var repo = await owner.Client.PostAsJsonAsync($"/api/projects/{id}/repository", new
        {
            installationId = 1, gitHubRepositoryId = repositoryId, owner = "example", name = "app-" + key,
            defaultBranch = "main", isBenchmarkFixture = false,
        });
        repo.EnsureSuccessStatusCode();

        var project = new SeedProject(id, key, owner, Guid.Empty);
        var taskId = await CreateTaskAsync(project, $"Seed task of project {key}");
        await DriveAsync(project, taskId, s => s == "Completed");
        return project with { CompletedTaskId = taskId };
    }

    public async Task AddMemberAsync(SeedProject project, TestUser user, ProjectRole role)
    {
        var response = await project.Owner.Client.PostAsJsonAsync($"/api/projects/{project.Id}/members", new { login = user.Login, role = role.ToString() });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>The tables a simulated task leaves empty, so that every project table has rows of both projects.</summary>
    private async Task AddRemainingRowsAsync(SeedProject project)
    {
        await using var scope = ProjectScopeFor(project.Id);
        var db = scope.ServiceProvider.GetRequiredService<AidwDbContext>();
        var pid = new ProjectId(project.Id);
        var repository = await db.Repositories.AsNoTracking().SingleAsync();
        var agentRun = await db.AgentRuns.AsNoTracking().FirstAsync();
        var sandboxRun = await db.SandboxRuns.AsNoTracking().FirstAsync();
        var artifact = await db.Artifacts.AsNoTracking().FirstAsync();

        db.Snapshots.Add(new RepoSnapshot { ProjectId = pid, RepositoryId = repository.Id, CommitSha = new string('1', 40) });
        db.ToolCalls.Add(new ToolCall { ProjectId = pid, AgentRunId = agentRun.Id, Tool = "read_file", Arguments = "{}", ResultSummary = "ok" });
        db.TestResults.Add(new TestResultRow { ProjectId = pid, SandboxRunId = sandboxRun.Id, TestName = "Sample.Test" });
        db.ReviewFindings.Add(new ReviewFindingRow { ProjectId = pid, ArtifactId = artifact.Id, FilePath = "src/Simulated.cs", Line = 1, Message = "note" });
        await db.SaveChangesAsync();
    }

    /// <summary>A DI scope that has entered the given project, like a request or a job.</summary>
    public AsyncServiceScope ProjectScopeFor(Guid projectId)
    {
        var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectScope>().Enter(new ProjectId(projectId));
        return scope;
    }

    // ---- Workflow ----

    public async Task<Guid> CreateTaskAsync(SeedProject project, string request = "Add a discount field to orders")
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{project.Id}/tasks") { Content = JsonContent.Create(new { request }) };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await project.Owner.Client.SendAsync(message);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    public async Task<JsonElement> GetTaskAsync(SeedProject project, Guid taskId) =>
        await project.Owner.Client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/tasks/{taskId}");

    public async Task<HttpResponseMessage> ApproveAsync(HttpClient client, Guid projectId, Guid taskId, string gate, string hash)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{projectId}/tasks/{taskId}/approvals")
        {
            Content = JsonContent.Create(new { gate, artifactHash = hash, decision = "Approve", migrationReviewed = true }),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(message);
    }

    public async Task RunStepAsync(Guid projectId, Guid taskId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<StepJob>().RunAsync(projectId, taskId, CancellationToken.None);
    }

    public async Task RunAdmissionAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AdmissionJob>().RunAsync(CancellationToken.None);
    }

    /// <summary>Plays the part of the Worker and the approving Owner until the task reaches the wanted state.</summary>
    public async Task DriveAsync(SeedProject project, Guid taskId, Func<string, bool> until)
    {
        for (var i = 0; i < 40; i++)
        {
            var task = await GetTaskAsync(project, taskId);
            var state = task.GetProperty("state").GetString()!;
            if (until(state)) return;
            if (state is "Completed" or "Failed" or "Cancelled" or "RolledBack")
                throw new InvalidOperationException($"Task ended in {state} before reaching the wanted state.");

            var pending = task.GetProperty("pendingApproval");
            if (pending.ValueKind == JsonValueKind.Object)
            {
                var approved = await ApproveAsync(project.Owner.Client, project.Id, taskId,
                    pending.GetProperty("gate").GetString()!, pending.GetProperty("artifactHash").GetString()!);
                approved.EnsureSuccessStatusCode();
            }
            else if (state == "Queued") await RunAdmissionAsync();
            else await RunStepAsync(project.Id, taskId);
        }
        throw new InvalidOperationException("Task did not reach the wanted state.");
    }

    /// <summary>Cancels a task a test created, so it does not use capacity needed by later tests.</summary>
    public async Task CancelAsync(SeedProject project, Guid taskId)
    {
        var response = await project.Owner.Client.PostAsync($"/api/projects/{project.Id}/tasks/{taskId}/cancel", null);
        if (response.StatusCode == HttpStatusCode.Accepted) await RunStepAsync(project.Id, taskId);
    }

    public Task PublishAsync(TaskEvent e) =>
        Services.GetRequiredService<IEventPublisher>().PublishAsync(e, CancellationToken.None);
}
