using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Infrastructure.Workflow;

public enum TransitionStatus
{
    Applied,
    /// <summary>The state machine does not allow this trigger in the task's current state.</summary>
    NotAllowed,
    /// <summary>The task changed since it was read (Version mismatch); reload and decide again.</summary>
    Conflict,
    NotFound,
}

public sealed record TransitionOutcome(TransitionStatus Status, TaskState? From, TaskState? To, EndReason Reason, string? Error)
{
    public bool Applied => Status == TransitionStatus.Applied;
}

/// <summary>
/// The only way a task changes state. Checks the transition table, the task's Version and the project scope,
/// then writes the new state, the transition row and the audit event in one transaction.
/// </summary>
public sealed class TransitionService(AidwDbContext db, AuditWriter audit, TimeProvider clock)
{
    /// <param name="withinTransaction">Optional extra rows written atomically with the transition, such as the Approval that caused it.</param>
    public async Task<TransitionOutcome> ApplyAsync(Guid taskId, Trigger trigger, string actor, int? expectedVersion, CancellationToken ct,
        Func<DevTask, CancellationToken, Task>? withinTransaction = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // The query filter limits this to the current project: another project's task is simply not found.
        var task = await db.Tasks.SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
            return new(TransitionStatus.NotFound, null, null, EndReason.None, "Task not found in this project.");
        if (expectedVersion is { } v && v != task.Version)
            return new(TransitionStatus.Conflict, task.State, null, EndReason.None, $"Task is at version {task.Version}, not {v}.");

        var from = task.State;
        var facts = task.Facts;
        if (trigger == Trigger.Retry)
        {
            var failedIn = await db.TaskTransitions.AsNoTracking()
                .Where(x => x.TaskId == taskId && x.ToState == TaskState.Failed)
                .OrderByDescending(x => x.Id).Select(x => x.FromState).FirstOrDefaultAsync(ct);
            facts = facts with { FailedIn = failedIn, Reason = task.EndReason };
        }
        var decision = StateMachine.Decide(facts, trigger);
        if (!decision.Allowed)
            return new(TransitionStatus.NotAllowed, from, null, EndReason.None, decision.Error);

        var now = clock.GetUtcNow();
        task.State = decision.To;
        task.Attempt = decision.NewAttempt;
        task.Replans = decision.NewReplans;
        task.CriticalFixUsed = decision.NewCriticalFixUsed;
        if (decision.Reason != EndReason.None) task.EndReason = decision.Reason;
        else if (trigger == Trigger.Retry) task.EndReason = EndReason.None;
        task.Version++;
        task.UpdatedAt = now;
        task.StateEnteredAt = now;
        if (!TaskStates.IsActive(task.State))
        {
            // Approval waits and terminal states hold no lease.
            task.LeaseOwner = null;
            task.LeaseExpiresAt = null;
        }

        db.TaskTransitions.Add(new TaskTransition
        {
            ProjectId = task.ProjectId,
            TaskId = task.Id,
            FromState = from,
            ToState = task.State,
            Trigger = trigger,
            Actor = actor,
            EndReason = decision.Reason,
            At = now,
        });

        if (withinTransaction is not null) await withinTransaction(task, ct);

        await audit.AppendAsync(new AuditEntry(
            ActorType: actor.StartsWith("user:", StringComparison.Ordinal) ? "User" : "Orchestrator",
            ActorId: actor,
            Action: "task.transition",
            Target: $"task:{task.Id}",
            Detail: $"{from} -> {task.State} on {trigger}" + (decision.Reason != EndReason.None ? $" ({decision.Reason})" : "")), ct);

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return new(TransitionStatus.Conflict, from, null, EndReason.None, "Task was changed by another process.");
        }

        return new(TransitionStatus.Applied, from, task.State, decision.Reason, null);
    }
}
