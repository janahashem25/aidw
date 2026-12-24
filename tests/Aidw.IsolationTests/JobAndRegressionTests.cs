using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aidw.Api.Auth;
using Aidw.Infrastructure.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Aidw.IsolationTests;

/// <summary>Background jobs stay inside their project.</summary>
[Collection(AidwCollection.Name)]
public sealed class JobTests(AidwFixture fx)
{
    [Fact]
    public async Task J1_a_job_with_the_wrong_project_does_nothing_and_is_audited()
    {
        var task = await fx.CreateTaskAsync(fx.B);
        try
        {
            await fx.DriveAsync(fx.B, task, s => s == "PreparingBaseline");
            var before = await StateOfAsync(fx.B.Id, task);

            await fx.RunStepAsync(fx.A.Id, task);

            Assert.Equal(before, await StateOfAsync(fx.B.Id, task));
            await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
            Assert.Equal(1L, await Sql.ScalarAsync<long>(asA,
                "SELECT count(*) FROM aidw.audit_events WHERE \"Action\" = 'job.project-mismatch' AND \"Target\" = @t", ("t", $"task:{task}")));
        }
        finally
        {
            await fx.CancelAsync(fx.B, task);
        }
    }

    [Fact]
    public async Task J2_the_same_job_run_twice_at_once_counts_once()
    {
        var task = await fx.CreateTaskAsync(fx.A);
        try
        {
            await fx.DriveAsync(fx.A, task, s => s == "PreparingBaseline");
            await Task.WhenAll(fx.RunStepAsync(fx.A.Id, task), fx.RunStepAsync(fx.A.Id, task));

            await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
            var t = ("t", (object)task);
            Assert.Equal(1L, await Sql.ScalarAsync<long>(asA, "SELECT count(*) FROM aidw.step_results WHERE \"TaskId\" = @t AND \"State\" = 'PreparingBaseline'", t));
            Assert.Equal(1L, await Sql.ScalarAsync<long>(asA, "SELECT count(*) FROM aidw.task_transitions WHERE \"TaskId\" = @t AND \"FromState\" = 'PreparingBaseline'", t));

            // The planning step calls the AI: two jobs at once must call it only once.
            await Task.WhenAll(fx.RunStepAsync(fx.A.Id, task), fx.RunStepAsync(fx.A.Id, task));
            Assert.Equal(1L, await Sql.ScalarAsync<long>(asA, "SELECT count(*) FROM aidw.agent_runs WHERE \"TaskId\" = @t", t));
        }
        finally
        {
            await fx.CancelAsync(fx.A, task);
        }
    }

    [Fact]
    public async Task J3_recovery_resumes_a_task_under_its_own_project()
    {
        var task = await fx.CreateTaskAsync(fx.A);
        try
        {
            // Admitted but never run: the same as a worker that died before taking the step.
            await fx.DriveAsync(fx.A, task, s => s == "PreparingBaseline");
            fx.Scheduler.Steps.Clear();

            await using (var scope = fx.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<RecoveryJob>().RunAsync(CancellationToken.None);

            var resumed = Assert.Single(fx.Scheduler.Steps, s => s.Task == task);
            Assert.Equal(fx.A.Id, resumed.Project);

            await fx.RunStepAsync(resumed.Project, resumed.Task);
            await using var asA = await Sql.OpenAsync(fx.AppConnection, fx.A.Id);
            Assert.Equal(1L, await Sql.ScalarAsync<long>(asA,
                "SELECT count(*) FROM aidw.step_results WHERE \"TaskId\" = @t AND \"State\" = 'PreparingBaseline'", ("t", task)));
        }
        finally
        {
            await fx.CancelAsync(fx.A, task);
        }
    }

    private async Task<string> StateOfAsync(Guid projectId, Guid taskId)
    {
        await using var conn = await Sql.OpenAsync(fx.AppConnection, projectId);
        var row = Assert.Single(await Sql.RowsAsync(conn, """
            SELECT t."State", t."Version",
                   (SELECT count(*) FROM aidw.artifacts a WHERE a."TaskId" = t."Id"),
                   (SELECT count(*) FROM aidw.agent_runs r WHERE r."TaskId" = t."Id"),
                   (SELECT count(*) FROM aidw.sandbox_runs s WHERE s."TaskId" = t."Id")
            FROM aidw.dev_tasks t WHERE t."Id" = @t
            """, ("t", taskId)));
        return string.Join("|", row);
    }
}

[Collection(AidwCollection.Name)]
public sealed class AuthAndRegressionTests(AidwFixture fx)
{
    [Fact]
    public async Task A1_dev_login_is_off_without_the_environment_variable()
    {
        Environment.SetEnvironmentVariable(AuthSetup.DevLoginVariable, null);
        try
        {
            using var client = fx.Factory.CreateClient();
            var response = await client.PostAsJsonAsync("/auth/dev-login", new { login = "intruder" });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AuthSetup.DevLoginVariable, "1");
        }
    }

    [Fact]
    public async Task E1_the_full_workflow_completes_as_the_runtime_role()
    {
        var taskId = await fx.CreateTaskAsync(fx.A);
        await fx.DriveAsync(fx.A, taskId, s => s == "Completed");

        var project = $"/api/projects/{fx.A.Id}";
        var task = await fx.GetTaskAsync(fx.A, taskId);
        Assert.Equal($"ai/task-{taskId:N}", task.GetProperty("branch").GetString());
        var usage = await fx.A.Owner.Client.GetFromJsonAsync<JsonElement>($"{project}/usage");
        Assert.True(usage.GetProperty("tokensIn").GetInt64() > 0);
        var audit = await fx.A.Owner.Client.GetFromJsonAsync<JsonElement>($"{project}/audit?take=500");
        Assert.True(audit.GetProperty("chainVerified").GetBoolean());
    }
}
