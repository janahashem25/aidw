using System.Diagnostics;
using Aidw.Domain.Capacity;
using Aidw.Domain.Projects;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aidw.Infrastructure.Jobs;

/// <summary>Enqueues workflow jobs. Every job carries its project, and verifies it before doing anything.</summary>
public interface IWorkflowScheduler
{
    void EnqueueStep(ProjectId project, Guid taskId);
    void EnqueueAdmission();
}

public sealed class HangfireWorkflowScheduler(IBackgroundJobClient jobs) : IWorkflowScheduler
{
    public void EnqueueStep(ProjectId project, Guid taskId) =>
        jobs.Enqueue<StepJob>(j => j.RunAsync(project.Value, taskId, CancellationToken.None));

    public void EnqueueAdmission() =>
        jobs.Enqueue<AdmissionJob>(j => j.RunAsync(CancellationToken.None));
}

public static class WorkerIdentity
{
    public static readonly string Id = $"{Environment.MachineName}:{Environment.ProcessId}";
}

/// <summary>
/// Runs the current step of one task. Hangfire creates a fresh DI scope per job, so the project scope
/// set here is used by nothing else. Retries are decided by the state machine, not by Hangfire.
/// </summary>
public sealed class StepJob(
    IProjectScope scope,
    AidwDbContext db,
    IEnumerable<IStepHandler> handlers,
    TransitionService transitions,
    LeaseService leases,
    StepResultStore steps,
    AuditWriter audit,
    IWorkflowScheduler scheduler,
    IEventPublisher events,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<StepJob> log)
{
    private static readonly TimeSpan MaxActiveTime = Domain.Budgets.BudgetLimits.Default.MaxActiveTime;

    [AutomaticRetry(Attempts = 0)]
    [Queue("steps")]
    public async Task RunAsync(Guid projectId, Guid taskId, CancellationToken ct)
    {
        var project = new ProjectId(projectId);
        scope.Enter(project);

        // Loaded under the job's project scope: a task of another project is simply not found.
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await RecordProjectMismatchAsync(taskId, ct);
            return;
        }
        if (!TaskStates.IsActive(task.State)) return;

        if (task.CancelRequested)
        {
            await ApplyAndContinueAsync(task, Trigger.Cancel, ct);
            return;
        }
        if (task.ActiveSeconds >= MaxActiveTime.TotalSeconds)
        {
            await ApplyAndContinueAsync(task, Trigger.Timeout, ct);
            return;
        }
        // One lease owner per job run, not per process: two jobs for the same task in one Worker must not both get it.
        var owner = $"{WorkerIdentity.Id}:{Guid.NewGuid():N}";
        if (!await leases.TryAcquireAsync(taskId, owner, ct))
        {
            log.LogInformation("Task {TaskId} is already leased by another job; skipping.", taskId);
            return;
        }

        using var renewCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewLoop = RenewLeaseLoopAsync(project, taskId, owner, renewCts.Token);
        var watch = Stopwatch.StartNew();
        try
        {
            var key = StepResultStore.KeyFor(task);
            var trigger = (await steps.FindAsync(key, ct))?.ResultTrigger ?? await RunHandlerAsync(task, key, ct);

            watch.Stop();
            var seconds = (int)Math.Ceiling(watch.Elapsed.TotalSeconds);
            await db.Tasks.Where(t => t.Id == taskId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ActiveSeconds, t => t.ActiveSeconds + seconds), ct);

            await ApplyAndContinueAsync(task, trigger, ct, owner);
        }
        finally
        {
            await renewCts.CancelAsync();
            try { await renewLoop; } catch (OperationCanceledException) { }
            await leases.ReleaseAsync(taskId, owner, CancellationToken.None);
        }
    }

    private async Task<Trigger> RunHandlerAsync(DevTask task, string key, CancellationToken ct)
    {
        var handler = handlers.SingleOrDefault(h => h.State == task.State)
            ?? throw new InvalidOperationException($"No step handler for state {task.State}.");

        StepOutput output;
        try
        {
            output = await handler.RunAsync(task, ct);
        }
        catch (BudgetExceededException ex)
        {
            output = new StepOutput(Trigger.BudgetExceeded, ex.Check.ToString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Step {State} of task {TaskId} failed.", task.State, task.Id);
            output = new StepOutput(Trigger.StepFailed, ex.Message);
        }

        db.ChangeTracker.Clear();
        var saved = await steps.TrySaveAsync(new StepResult
        {
            IdempotencyKey = key,
            ProjectId = task.ProjectId,
            TaskId = task.Id,
            State = task.State,
            Attempt = task.Attempt,
            Outcome = output.Trigger is Trigger.StepFailed or Trigger.BudgetExceeded ? StepOutcome.Failed : StepOutcome.Succeeded,
            ResultTrigger = output.Trigger,
            ResultJson = output.Detail is null ? null : System.Text.Json.JsonSerializer.Serialize(new { detail = output.Detail }),
            At = clock.GetUtcNow(),
        }, ct);

        // Another run of the same step finished first: use its result, so the step counts once.
        return saved ? output.Trigger : (await steps.FindAsync(key, ct))!.ResultTrigger;
    }

    private async Task ApplyAndContinueAsync(DevTask task, Trigger trigger, CancellationToken ct, string? owner = null)
    {
        db.ChangeTracker.Clear();
        var outcome = await transitions.ApplyAsync(task.Id, trigger, $"worker:{WorkerIdentity.Id}", task.Version, ct);
        if (!outcome.Applied)
        {
            log.LogWarning("Transition {Trigger} on task {TaskId} not applied: {Status} {Error}", trigger, task.Id, outcome.Status, outcome.Error);
            return;
        }

        // Release before the next step is enqueued, so that job can take the lease at once.
        if (owner is not null) await leases.ReleaseAsync(task.Id, owner, ct);

        var state = outcome.To!.Value;
        await events.PublishAsync(new TaskEvent("TaskStateChanged", task.ProjectId.Value, task.Id, state.ToString(), task.Version + 1), ct);
        if (TaskStates.GateOf(state) is { } gate)
            await events.PublishAsync(new TaskEvent("ApprovalRequested", task.ProjectId.Value, task.Id, state.ToString(), Gate: gate.ToString()), ct);

        if (TaskStates.IsActive(state)) scheduler.EnqueueStep(task.ProjectId, task.Id);
        if (TaskStates.IsTerminal(state)) scheduler.EnqueueAdmission(); // a slot was freed
    }

    private async Task RecordProjectMismatchAsync(Guid taskId, CancellationToken ct)
    {
        log.LogWarning("Job for task {TaskId} does not match project {Project}; stopped before any side effect.", taskId, scope.Current);
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await audit.AppendAsync(new AuditEntry("Orchestrator", WorkerIdentity.Id, "job.project-mismatch", $"task:{taskId}",
            Decision: "Deny", PolicyRule: "project.scope"), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task RenewLeaseLoopAsync(ProjectId project, Guid taskId, string owner, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(LeaseService.RenewEvery, ct);
            // A separate scope and DbContext: the job's own context is busy with the step.
            await using var s = scopes.CreateAsyncScope();
            s.ServiceProvider.GetRequiredService<IProjectScope>().Enter(project);
            await s.ServiceProvider.GetRequiredService<LeaseService>().RenewAsync(taskId, owner, ct);
        }
    }
}

/// <summary>Starts queued tasks within platform and project limits, round-robin across projects.</summary>
public sealed class AdmissionJob(
    PlatformQueries platform,
    IServiceScopeFactory scopes,
    IOptions<CapacityOptions> capacity,
    ILogger<AdmissionJob> log)
{
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task RunAsync(CancellationToken ct)
    {
        var queued = await platform.QueuedTasksAsync(ct);
        if (queued.Count == 0) return;

        var active = await platform.ActiveCountsAsync(ct);
        var maxPerProject = await platform.ProjectMaxActiveAsync(ct);
        var admit = AdmissionScheduler.PickAdmissible(queued, active, capacity.Value.ToLimits(),
            p => maxPerProject.TryGetValue(p, out var m) ? m : new ProjectSettings().MaxActiveWorkflows);

        foreach (var q in admit)
        {
            // One scope per task, entered into that task's project.
            await using var s = scopes.CreateAsyncScope();
            s.ServiceProvider.GetRequiredService<IProjectScope>().Enter(q.ProjectId);
            var outcome = await s.ServiceProvider.GetRequiredService<TransitionService>()
                .ApplyAsync(q.TaskId, Trigger.Start, "system:admission", null, ct);
            if (!outcome.Applied) continue;

            await s.ServiceProvider.GetRequiredService<IEventPublisher>()
                .PublishAsync(new TaskEvent("TaskStateChanged", q.ProjectId.Value, q.TaskId, outcome.To.ToString()), ct);
            s.ServiceProvider.GetRequiredService<IWorkflowScheduler>().EnqueueStep(q.ProjectId, q.TaskId);
            log.LogInformation("Admitted task {TaskId} of project {ProjectId}.", q.TaskId, q.ProjectId);
        }
    }
}

/// <summary>Resumes tasks whose worker died, and cancels approvals that waited too long. Runs every minute.</summary>
public sealed class RecoveryJob(
    PlatformQueries platform,
    IServiceScopeFactory scopes,
    IWorkflowScheduler scheduler,
    TimeProvider clock,
    ILogger<RecoveryJob> log)
{
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60)]
    public async Task RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        foreach (var (project, task) in await platform.RecoverCandidatesAsync(now, ct))
        {
            log.LogWarning("Resuming task {TaskId} of project {ProjectId}: its lease expired.", task, project);
            scheduler.EnqueueStep(project, task); // same idempotency key: the step returns its stored result or runs once
        }

        foreach (var (project, task) in await platform.ExpiredApprovalsAsync(now, ct))
        {
            await using var s = scopes.CreateAsyncScope();
            s.ServiceProvider.GetRequiredService<IProjectScope>().Enter(project);
            var outcome = await s.ServiceProvider.GetRequiredService<TransitionService>()
                .ApplyAsync(task, Trigger.ApprovalExpired, "system:expiry", null, ct);
            if (outcome.Applied)
                await s.ServiceProvider.GetRequiredService<IEventPublisher>()
                    .PublishAsync(new TaskEvent("TaskStateChanged", project.Value, task, outcome.To.ToString()), ct);
        }

        scheduler.EnqueueAdmission();
    }
}
