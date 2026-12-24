using Aidw.Domain.Common;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Infrastructure.Workflow;

/// <summary>Leases mark which worker runs a task's current step. An expired lease means the worker died and the step is resumed.</summary>
public sealed class LeaseService(AidwDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(15);

    /// <summary>Takes the lease when it is free, expired or already ours. Returns false when another live worker holds it.</summary>
    public async Task<bool> TryAcquireAsync(Guid taskId, string owner, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var until = now + LeaseDuration;
        var rows = await db.Tasks
            .Where(t => t.Id == taskId && (t.LeaseOwner == null || t.LeaseExpiresAt < now || t.LeaseOwner == owner))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseOwner, owner).SetProperty(t => t.LeaseExpiresAt, until), ct);
        return rows == 1;
    }

    public async Task<bool> RenewAsync(Guid taskId, string owner, CancellationToken ct)
    {
        var until = clock.GetUtcNow() + LeaseDuration;
        var rows = await db.Tasks
            .Where(t => t.Id == taskId && t.LeaseOwner == owner)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, until), ct);
        return rows == 1;
    }

    public Task ReleaseAsync(Guid taskId, string owner, CancellationToken ct) =>
        db.Tasks
            .Where(t => t.Id == taskId && t.LeaseOwner == owner)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseOwner, (string?)null).SetProperty(t => t.LeaseExpiresAt, (DateTimeOffset?)null), ct);
}

/// <summary>Stores each step's result under its idempotency key, so a repeated job returns the stored result instead of running again.</summary>
public sealed class StepResultStore(AidwDbContext db)
{
    public static string KeyFor(DevTask task) =>
        IdempotencyKeys.Step(task.ProjectId, task.Id, task.State, task.Attempt, task.Replans);

    public Task<StepResult?> FindAsync(string key, CancellationToken ct) =>
        db.StepResults.AsNoTracking().SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);

    /// <summary>Saves the result. Returns false when another run already saved a result for the same key.</summary>
    public async Task<bool> TrySaveAsync(StepResult result, CancellationToken ct)
    {
        db.StepResults.Add(result);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(result).State = EntityState.Detached;
            if (await FindAsync(result.IdempotencyKey, ct) is not null) return false;
            throw;
        }
    }
}
