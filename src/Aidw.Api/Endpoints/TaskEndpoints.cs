using System.Text.Json;
using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Jobs;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Api.Endpoints;

public sealed record CreateTaskRequest(string Request, string? Title, long? TokenBudget, decimal? CostBudgetUsd);

public sealed record BudgetDto(long TokenBudget, decimal CostBudgetUsd, long TokensUsed, decimal CostUsedUsd, int ActiveSeconds);
public sealed record PendingApprovalDto(string Gate, Guid ArtifactId, string ArtifactHash, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt, bool HasMigrations);
public sealed record TaskDto(
    Guid Id, Guid ProjectId, string Title, string Request, string Mode, string State, string EndReason,
    int Attempt, int MaxAttempts, int Replans, string? BaseSha, string? Branch, int? PrNumber,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, BudgetDto Budget, PendingApprovalDto? PendingApproval);

public sealed record ApprovalRequest(ApprovalGate Gate, string ArtifactHash, string Decision, string? Comment, bool MigrationReviewed);

public sealed record TimelineEventDto(string Kind, DateTimeOffset At, object Data);
public sealed record ArtifactDto(Guid Id, string Kind, int Attempt, string ContentHash, DateTimeOffset CreatedAt, JsonElement Content);

public static class TaskEndpoints
{
    public static void MapTaskEndpoints(this RouteGroupBuilder p)
    {
        p.MapPost("/tasks", async (
            CreateTaskRequest req,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            HttpContext http, AidwDbContext db, AuditWriter audit, IWorkflowScheduler scheduler, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (access.Role != ProjectRole.Owner)
                return Results.Problem(statusCode: 403, title: "Not allowed", detail: "Only project Owners create tasks.");
            if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
                return Results.Problem(statusCode: 400, title: "Idempotency-Key header required", detail: "Send a unique key (up to 100 characters) per new task.");
            if (string.IsNullOrWhiteSpace(req.Request) || req.Request.Length > 20_000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = ["Describe the change (up to 20,000 characters)."] });

            var existing = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.CreateIdempotencyKey == idempotencyKey, ct);
            if (existing is not null) return Results.Ok(await ToDtoAsync(db, existing, ct));

            var repo = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(ct);
            if (repo is null) return Results.Conflict(new { error = "Connect a repository to this project first." });
            var settings = (await db.ProjectSettingRows.AsNoTracking().SingleAsync(ct)).Settings;

            var task = new DevTask
            {
                ProjectId = access.ProjectId,
                RepositoryId = repo.Id,
                Mode = TaskMode.Interactive,
                Title = string.IsNullOrWhiteSpace(req.Title) ? Shorten(req.Request, 120) : req.Title.Trim(),
                Request = req.Request.Trim(),
                TokenBudget = Math.Min(req.TokenBudget ?? settings.TaskTokenBudget, settings.TaskTokenBudget),
                CostBudgetUsd = Math.Min(req.CostBudgetUsd ?? settings.TaskCostBudgetUsd, settings.TaskCostBudgetUsd),
                CreatedBy = access.User.Id,
                CreateIdempotencyKey = idempotencyKey,
            };

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Tasks.Add(task);
            await audit.AppendAsync(new AuditEntry("User", access.User.Login, "task.create", $"task:{task.Id}", Detail: task.Title), ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await events.PublishAsync(new TaskEvent("TaskStateChanged", task.ProjectId.Value, task.Id, task.State.ToString(), task.Version), ct);
            scheduler.EnqueueAdmission();
            return Results.Created($"/api/projects/{access.ProjectId}/tasks/{task.Id}", await ToDtoAsync(db, task, ct));
        });

        p.MapGet("/tasks", async (AidwDbContext db, TaskState? state, int? take, CancellationToken ct) =>
        {
            var q = db.Tasks.AsNoTracking();
            if (state is { } s) q = q.Where(t => t.State == s);
            var tasks = await q.OrderByDescending(t => t.CreatedAt).Take(Math.Clamp(take ?? 50, 1, 200)).ToListAsync(ct);
            var list = new List<TaskDto>(tasks.Count);
            foreach (var t in tasks) list.Add(await ToDtoAsync(db, t, ct));
            return Results.Ok(list);
        });

        p.MapGet("/tasks/{taskId:guid}", async (Guid taskId, AidwDbContext db, CancellationToken ct) =>
        {
            var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
            return task is null ? Results.NotFound() : Results.Ok(await ToDtoAsync(db, task, ct));
        });

        p.MapGet("/tasks/{taskId:guid}/timeline", async (Guid taskId, AidwDbContext db, CancellationToken ct) =>
        {
            if (!await db.Tasks.AnyAsync(t => t.Id == taskId, ct)) return Results.NotFound();

            var transitions = await db.TaskTransitions.AsNoTracking().Where(x => x.TaskId == taskId).ToListAsync(ct);
            var agentRuns = await db.AgentRuns.AsNoTracking().Where(x => x.TaskId == taskId).ToListAsync(ct);
            var sandboxRuns = await db.SandboxRuns.AsNoTracking().Where(x => x.TaskId == taskId).ToListAsync(ct);
            var approvals = await db.Approvals.AsNoTracking().Where(x => x.TaskId == taskId).ToListAsync(ct);

            var timeline = transitions.Select(t => new TimelineEventDto("Transition", t.At,
                    new { from = t.FromState?.ToString(), to = t.ToState.ToString(), trigger = t.Trigger.ToString(), actor = t.Actor, endReason = t.EndReason.ToString() }))
                .Concat(agentRuns.Select(a => new TimelineEventDto("AgentRun", a.StartedAt,
                    new { agent = a.Agent.ToString(), a.Attempt, a.Model, a.TokensIn, a.TokensOut, a.CostUsd, status = a.Status.ToString(), endedAt = a.EndedAt })))
                .Concat(sandboxRuns.Select(s => new TimelineEventDto("SandboxRun", s.StartedAt,
                    new { runKind = s.Kind.ToString(), s.Attempt, s.ExitCode, s.DurationMs, s.BuildSucceeded, s.CommitSha })))
                .Concat(approvals.Select(a => new TimelineEventDto("Approval", a.At,
                    new { gate = a.Gate.ToString(), decision = a.Decision.ToString(), by = a.UserId, a.Comment })))
                .OrderBy(e => e.At)
                .ToList();
            return Results.Ok(timeline);
        });

        p.MapGet("/tasks/{taskId:guid}/artifacts", async (Guid taskId, AidwDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Artifacts.AsNoTracking().Where(a => a.TaskId == taskId).OrderBy(a => a.CreatedAt)
                .Select(a => new { a.Id, Kind = a.Kind.ToString(), a.Attempt, a.ContentHash, a.CreatedAt }).ToListAsync(ct)));

        p.MapGet("/tasks/{taskId:guid}/artifacts/{artifactId:guid}", async (Guid taskId, Guid artifactId, AidwDbContext db, CancellationToken ct) =>
        {
            var a = await db.Artifacts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == artifactId && x.TaskId == taskId, ct);
            if (a is null) return Results.NotFound();
            using var doc = JsonDocument.Parse(a.ContentJson);
            return Results.Ok(new ArtifactDto(a.Id, a.Kind.ToString(), a.Attempt, a.ContentHash, a.CreatedAt, doc.RootElement.Clone()));
        });

        p.MapPost("/tasks/{taskId:guid}/approvals", async (
            Guid taskId, ApprovalRequest req,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            HttpContext http, AidwDbContext db, ArtifactService artifacts, TransitionService transitions, IPolicyEngine policy,
            IWorkflowScheduler scheduler, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
                return Results.Problem(statusCode: 400, title: "Idempotency-Key header required");
            if (await db.Approvals.AsNoTracking().AnyAsync(a => a.IdempotencyKey == idempotencyKey, ct))
                return Results.Ok(new { status = "already-recorded" });

            var decision = req.Decision switch
            {
                "Approve" => (ApprovalDecision?)ApprovalDecision.Approved,
                "Reject" => ApprovalDecision.Rejected,
                _ => null,
            };
            if (decision is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["decision"] = ["Use Approve or Reject."] });

            var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
            if (task is null) return Results.NotFound();

            var policyDecision = policy.Evaluate(access.Actor, PolicyAction.Approve, access.Context(task.ProjectId) with { Mode = task.Mode });
            if (!policyDecision.IsAllowed)
                return Results.Problem(statusCode: 403, title: "Not allowed", detail: policyDecision.Detail ?? $"Rule {policyDecision.Rule}.");

            if (TaskStates.GateOf(task.State) != req.Gate)
                return Results.Conflict(new { error = $"Task is in {task.State}; there is no pending {req.Gate} approval." });

            var artifact = await artifacts.LatestForGateAsync(task.Id, req.Gate, ct);
            if (artifact is null || artifact.ContentHash != req.ArtifactHash)
                return Results.Conflict(new { error = "The artifact changed since you reviewed it. Reload and review the current version." });

            if (req.Gate == ApprovalGate.Diff && decision == ApprovalDecision.Approved && !req.MigrationReviewed && await PlanHasMigrationsAsync(db, artifacts, task.Id, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["migrationReviewed"] = ["This change includes database migrations. Confirm you reviewed them."] });

            var trigger = decision == ApprovalDecision.Approved ? Trigger.Approve : Trigger.Reject;
            var outcome = await transitions.ApplyAsync(task.Id, trigger, access.ActorLabel, task.Version, ct, (t, _) =>
            {
                db.Approvals.Add(new Approval
                {
                    ProjectId = t.ProjectId,
                    TaskId = t.Id,
                    ArtifactId = artifact.Id,
                    ArtifactHash = artifact.ContentHash,
                    Gate = req.Gate,
                    Decision = decision.Value,
                    Comment = req.Comment,
                    UserId = access.User.Id,
                    IdempotencyKey = idempotencyKey,
                });
                return Task.CompletedTask;
            });

            if (!outcome.Applied)
                return Results.Conflict(new { error = outcome.Error ?? "The task changed. Reload and try again." });

            await events.PublishAsync(new TaskEvent("TaskStateChanged", task.ProjectId.Value, task.Id, outcome.To.ToString(), task.Version + 1), ct);
            if (TaskStates.IsActive(outcome.To!.Value)) scheduler.EnqueueStep(task.ProjectId, task.Id);
            if (TaskStates.IsTerminal(outcome.To.Value)) scheduler.EnqueueAdmission();
            return Results.Ok(new { state = outcome.To.ToString() });
        });

        p.MapPost("/tasks/{taskId:guid}/cancel", async (Guid taskId, HttpContext http, AidwDbContext db, TransitionService transitions,
            IPolicyEngine policy, IWorkflowScheduler scheduler, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            if (policy.Check(access, PolicyAction.CancelTask) is { } denied) return denied;

            var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
            if (task is null) return Results.NotFound();
            if (TaskStates.IsTerminal(task.State)) return Results.Conflict(new { error = $"Task is already {task.State}." });

            // Running steps see the flag between actions and stop themselves; waiting tasks are cancelled at once.
            await db.Tasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.CancelRequested, true), ct);
            if (!TaskStates.IsActive(task.State))
            {
                var outcome = await transitions.ApplyAsync(taskId, Trigger.Cancel, access.ActorLabel, null, ct);
                if (outcome.Applied)
                {
                    await events.PublishAsync(new TaskEvent("TaskStateChanged", task.ProjectId.Value, task.Id, outcome.To.ToString()), ct);
                    scheduler.EnqueueAdmission();
                }
                return Results.Ok(new { state = outcome.To?.ToString() ?? task.State.ToString() });
            }
            return Results.Accepted(value: new { state = task.State.ToString(), cancelRequested = true });
        });

        p.MapPost("/tasks/{taskId:guid}/retry", async (Guid taskId, HttpContext http, AidwDbContext db, TransitionService transitions,
            IWorkflowScheduler scheduler, IEventPublisher events, CancellationToken ct) =>
        {
            var access = ProjectAccess.From(http);
            // A retry spends the budget again, so it is limited to those who may create tasks.
            if (access.Role != ProjectRole.Owner)
                return Results.Problem(statusCode: 403, title: "Not allowed", detail: "Only project Owners retry tasks.");

            var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
            if (task is null) return Results.NotFound();

            var outcome = await transitions.ApplyAsync(taskId, Trigger.Retry, access.ActorLabel, task.Version, ct);
            if (!outcome.Applied) return Results.Conflict(new { error = outcome.Error ?? "The task changed. Reload and try again." });

            await events.PublishAsync(new TaskEvent("TaskStateChanged", task.ProjectId.Value, task.Id, outcome.To.ToString(), task.Version + 1), ct);
            scheduler.EnqueueStep(task.ProjectId, task.Id);
            return Results.Ok(new { state = outcome.To.ToString() });
        });

        p.MapPost("/tasks/{taskId:guid}/rollback", () =>
            Results.Problem(statusCode: StatusCodes.Status501NotImplemented, title: "Not available yet",
                detail: "Rollback closes the pull request and deletes the branch; it arrives with GitHub publishing in Phase 4."));
    }

    private static async Task<bool> PlanHasMigrationsAsync(AidwDbContext db, ArtifactService artifacts, Guid taskId, CancellationToken ct)
    {
        var plan = await artifacts.LatestForGateAsync(taskId, ApprovalGate.Plan, ct);
        if (plan is null) return false;
        using var doc = JsonDocument.Parse(plan.ContentJson);
        return doc.RootElement.TryGetProperty("migrations", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0;
    }

    private static async Task<TaskDto> ToDtoAsync(AidwDbContext db, DevTask t, CancellationToken ct)
    {
        PendingApprovalDto? pending = null;
        if (TaskStates.GateOf(t.State) is { } gate)
        {
            var kind = gate == ApprovalGate.Plan ? ArtifactKind.Plan : ArtifactKind.ChangeSet;
            var artifact = await db.Artifacts.AsNoTracking().Where(a => a.TaskId == t.Id && a.Kind == kind)
                .OrderByDescending(a => a.CreatedAt).FirstOrDefaultAsync(ct);
            var expiryDays = (await db.ProjectSettingRows.AsNoTracking().SingleAsync(ct)).Settings.ApprovalExpiryDays;
            if (artifact is not null)
            {
                var hasMigrations = false;
                if (gate == ApprovalGate.Diff)
                {
                    var plan = await db.Artifacts.AsNoTracking().Where(a => a.TaskId == t.Id && a.Kind == ArtifactKind.Plan)
                        .OrderByDescending(a => a.CreatedAt).Select(a => a.ContentJson).FirstOrDefaultAsync(ct);
                    if (plan is not null)
                    {
                        using var doc = JsonDocument.Parse(plan);
                        hasMigrations = doc.RootElement.TryGetProperty("migrations", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0;
                    }
                }
                pending = new PendingApprovalDto(gate.ToString(), artifact.Id, artifact.ContentHash, t.StateEnteredAt, t.StateEnteredAt.AddDays(expiryDays), hasMigrations);
            }
        }

        return new TaskDto(t.Id, t.ProjectId.Value, t.Title, t.Request, t.Mode.ToString(), t.State.ToString(), t.EndReason.ToString(),
            t.Attempt, StateMachine.MaxCodingAttempts, t.Replans, t.BaseSha, t.Branch, t.PrNumber, t.CreatedAt, t.UpdatedAt, t.Version,
            new BudgetDto(t.TokenBudget, t.CostBudgetUsd, t.TokensUsed, t.CostUsedUsd, t.ActiveSeconds), pending);
    }

    private static string Shorten(string s, int max)
    {
        var line = s.Trim().Split('\n')[0].Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }
}
