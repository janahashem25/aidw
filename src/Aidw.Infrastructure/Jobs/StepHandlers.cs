using Aidw.Domain.Contracts;
using Aidw.Domain.Patches;
using Aidw.Domain.Policy;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Infrastructure.Jobs;

/// <summary>What a step produced: the trigger to apply next, and an optional note for the step result.</summary>
public sealed record StepOutput(Trigger Trigger, string? Detail = null);

/// <summary>Runs the work of one active state. Handlers produce data; only the StepJob changes state.</summary>
public interface IStepHandler
{
    TaskState State { get; }
    Task<StepOutput> RunAsync(DevTask task, CancellationToken ct);
}

// Phase 1 handlers. They exercise the full workflow (artifacts, approvals, budgets, audit, recovery)
// with simulated agents and sandbox runs. Phases 2-4 replace them with the real indexer, agents and sandbox.

public sealed class SimulatedBaselineHandler(AidwDbContext db, TimeProvider clock) : IStepHandler
{
    public TaskState State => TaskState.PreparingBaseline;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        var sha = task.BaseSha ?? "0000000000000000000000000000000000000000";
        await db.Tasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.BaseSha, sha), ct);
        for (var run = 1; run <= 2; run++)
        {
            db.SandboxRuns.Add(new SandboxRun
            {
                ProjectId = task.ProjectId, TaskId = task.Id, Kind = SandboxRunKind.Baseline, Attempt = 0,
                CommitSha = sha, ImageDigest = "simulated", Command = "dotnet test (simulated)",
                BuildSucceeded = true, ExitCode = 0, DurationMs = 1, StartedAt = clock.GetUtcNow(),
            });
        }
        await db.SaveChangesAsync(ct);
        return new StepOutput(Trigger.BaselineReady);
    }
}

public sealed class SimulatedPlanningHandler(IModelGateway model, ArtifactService artifacts) : IStepHandler
{
    public TaskState State => TaskState.Planning;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        var answer = await model.CompleteAsync(task, ActorKind.Planner, "You are the Planner. Produce an implementation plan.", task.Request, ct);
        var plan = new Plan
        {
            ProjectId = task.ProjectId, TaskId = task.Id, Attempt = task.Attempt, SnapshotSha = task.BaseSha ?? "",
            Summary = $"Simulated plan for: {task.Title}",
            Steps = [new PlanStep(1, "Simulated step; the real Planner arrives in Phase 3."), new PlanStep(2, answer.Text)],
            Files = [new PlanFileChange("src/Simulated.cs", FileChange.Modify, "Simulated change")],
            TestStrategy = "Run the existing test suite.",
            Complexity = Complexity.Low,
        };
        await artifacts.AddAsync(task, ArtifactKind.Plan, plan, ct);
        return new StepOutput(Trigger.PlanProduced);
    }
}

public sealed class SimulatedCodingHandler(IModelGateway model, ArtifactService artifacts) : IStepHandler
{
    public TaskState State => TaskState.Coding;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        await model.CompleteAsync(task, ActorKind.Coder, "You are the Coder. Produce unified diffs for the approved plan.", task.Request, ct);
        var changeSet = new ChangeSet
        {
            ProjectId = task.ProjectId, TaskId = task.Id, Attempt = task.Attempt, SnapshotSha = task.BaseSha ?? "",
            Patches = [new ProposedPatch("src/Simulated.cs",
                $"--- a/src/Simulated.cs\n+++ b/src/Simulated.cs\n@@ -1,1 +1,2 @@\n // simulated\n+// attempt {task.Attempt}: {task.Title}\n")],
            Notes = "Simulated change set (Phase 1).",
        };
        await artifacts.AddAsync(task, ArtifactKind.ChangeSet, changeSet, ct);
        return new StepOutput(Trigger.PatchesValid);
    }
}

public sealed class SimulatedTestingHandler(AidwDbContext db, TimeProvider clock) : IStepHandler
{
    public TaskState State => TaskState.Testing;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        db.SandboxRuns.Add(new SandboxRun
        {
            ProjectId = task.ProjectId, TaskId = task.Id, Kind = SandboxRunKind.Candidate, Attempt = task.Attempt,
            CommitSha = task.BaseSha ?? "", ImageDigest = "simulated", Command = "dotnet test (simulated)",
            BuildSucceeded = true, ExitCode = 0, DurationMs = 1, StartedAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        return new StepOutput(Trigger.TestsPassed);
    }
}

public sealed class SimulatedReviewHandler(IModelGateway model, ArtifactService artifacts) : IStepHandler
{
    public TaskState State => TaskState.Reviewing;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        await model.CompleteAsync(task, ActorKind.Reviewer, "You are the Reviewer. Review the final diff.", task.Request, ct);
        var report = new ReviewReport { ProjectId = task.ProjectId, TaskId = task.Id, Attempt = task.Attempt, SnapshotSha = task.BaseSha ?? "" };
        await artifacts.AddAsync(task, ArtifactKind.ReviewReport, report, ct);
        return new StepOutput(report.HasCritical ? Trigger.ReviewCritical : Trigger.ReviewClean);
    }
}

public sealed class SimulatedPublishingHandler(AidwDbContext db) : IStepHandler
{
    public TaskState State => TaskState.Publishing;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        // Phase 4 pushes the approved patch and opens the pull request. Here we only record the branch name.
        var branch = $"ai/task-{task.Id:N}";
        await db.Tasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Branch, branch), ct);
        return new StepOutput(Trigger.Published, "Simulated publish: no push in Phase 1.");
    }
}
