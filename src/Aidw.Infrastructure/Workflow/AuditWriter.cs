using Aidw.Domain.Common;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aidw.Infrastructure.Workflow;

public sealed record AuditEntry(
    string ActorType,
    string? ActorId,
    string Action,
    string? Target = null,
    string? Decision = null,
    string? PolicyRule = null,
    string? Detail = null);

/// <summary>
/// Appends to the hash-chained audit log: the current project's chain inside a project scope, the platform chain outside one.
/// Must run inside a database transaction; the caller saves changes and commits.
/// </summary>
public sealed class AuditWriter(AidwDbContext db, TimeProvider clock)
{
    public async Task<AuditEvent> AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Audit events must be written inside a transaction.");

        ProjectId? project = db.Scope.HasProject ? db.Scope.Current : null;
        var chain = AuditChain.ChainKey(project);

        // Serialize writers of the same chain until this transaction commits.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({chain}))", ct);

        var last = await db.AuditEvents
            .Where(a => a.ChainKey == chain)
            .OrderByDescending(a => a.Seq)
            .Select(a => new { a.Seq, a.Hash })
            .FirstOrDefaultAsync(ct);

        // Events added earlier in this same unit of work are not in the database yet.
        var pending = db.ChangeTracker.Entries<AuditEvent>()
            .Where(e => e.State == EntityState.Added && e.Entity.ChainKey == chain)
            .Select(e => e.Entity)
            .OrderByDescending(e => e.Seq)
            .FirstOrDefault();

        var (prevSeq, prevHash) = pending is not null
            ? (pending.Seq, pending.Hash)
            : last is not null ? (last.Seq, last.Hash) : (0L, AuditChain.Genesis);

        // PostgreSQL stores microseconds; hash exactly the value that will be read back.
        var at = TruncateToMicroseconds(clock.GetUtcNow());
        var seq = prevSeq + 1;
        var ev = new AuditEvent
        {
            ProjectId = project,
            ChainKey = chain,
            Seq = seq,
            At = at,
            ActorType = entry.ActorType,
            ActorId = entry.ActorId,
            Action = entry.Action,
            Target = entry.Target,
            Decision = entry.Decision,
            PolicyRule = entry.PolicyRule,
            Detail = entry.Detail,
            PrevHash = prevHash,
            Hash = AuditChain.ComputeHash(prevHash, chain, seq, at, entry.ActorType, entry.ActorId, entry.Action,
                entry.Target, entry.Decision, entry.PolicyRule, entry.Detail),
        };
        db.AuditEvents.Add(ev);
        return ev;
    }

    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset t) =>
        new(t.UtcTicks - t.UtcTicks % 10, TimeSpan.Zero);

    /// <summary>Recomputes the current chain. Returns the first broken sequence number, or null when the chain is intact.</summary>
    public async Task<long?> VerifyChainAsync(CancellationToken ct)
    {
        ProjectId? project = db.Scope.HasProject ? db.Scope.Current : null;
        var chain = AuditChain.ChainKey(project);
        var prev = AuditChain.Genesis;
        long expectedSeq = 1;
        await foreach (var e in db.AuditEvents.AsNoTracking().Where(a => a.ChainKey == chain).OrderBy(a => a.Seq).AsAsyncEnumerable().WithCancellation(ct))
        {
            var hash = AuditChain.ComputeHash(prev, chain, e.Seq, e.At, e.ActorType, e.ActorId, e.Action, e.Target, e.Decision, e.PolicyRule, e.Detail);
            if (e.Seq != expectedSeq || e.PrevHash != prev || e.Hash != hash) return e.Seq;
            prev = e.Hash;
            expectedSeq++;
        }
        return null;
    }
}
