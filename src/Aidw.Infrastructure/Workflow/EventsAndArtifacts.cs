using System.Text.Json;
using Aidw.Domain.Common;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Aidw.Infrastructure.Workflow;

/// <summary>
/// A notification for the SignalR hub. Clients refetch the data through REST; events carry IDs only.
/// <see cref="MembershipChanged"/> events are never forwarded to clients: the Api uses them to revoke group access.
/// </summary>
public sealed record TaskEvent(
    string Type, Guid ProjectId, Guid TaskId,
    string? State = null, int? Version = null, string? Gate = null,
    Guid? UserId = null, string? Reason = null)
{
    public const string MembershipChanged = "MembershipChanged";

    /// <summary>A member was removed or changed role (userId set), or the project was archived (userId null).</summary>
    public static TaskEvent Membership(Guid projectId, Guid? userId, string reason) =>
        new(MembershipChanged, projectId, Guid.Empty, UserId: userId, Reason: reason);
}

public interface IEventPublisher
{
    Task PublishAsync(TaskEvent e, CancellationToken ct);
}

/// <summary>Publishes through PostgreSQL NOTIFY, so events from any Worker process reach every Api instance. Uses the platform pool.</summary>
public sealed class PgNotifyEventPublisher([FromKeyedServices(PlatformDataSources.PlatformKey)] NpgsqlDataSource dataSource) : IEventPublisher
{
    public const string Channel = "aidw_events";

    public async Task PublishAsync(TaskEvent e, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT pg_notify(@c, @p)");
        cmd.Parameters.AddWithValue("c", Channel);
        cmd.Parameters.AddWithValue("p", JsonSerializer.Serialize(e, AidwDbContext.JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Immutable, hashed artifacts. Approvals are bound to the hash of the artifact they approve.</summary>
public sealed class ArtifactService(AidwDbContext db)
{
    public async Task<Artifact> AddAsync(DevTask task, ArtifactKind kind, object content, CancellationToken ct)
    {
        db.Scope.EnsureOwned(task);
        var json = JsonSerializer.Serialize(content, AidwDbContext.JsonOptions);
        var artifact = new Artifact
        {
            ProjectId = task.ProjectId,
            TaskId = task.Id,
            Kind = kind,
            Attempt = task.Attempt,
            ContentJson = json,
            ContentHash = Hashing.Sha256(json),
        };
        db.Artifacts.Add(artifact);
        await db.SaveChangesAsync(ct);
        return artifact;
    }

    /// <summary>The artifact an approval gate decides on: the latest plan, or the latest change set for the diff and PR gates.</summary>
    public Task<Artifact?> LatestForGateAsync(Guid taskId, ApprovalGate gate, CancellationToken ct)
    {
        var kind = gate == ApprovalGate.Plan ? ArtifactKind.Plan : ArtifactKind.ChangeSet;
        return db.Artifacts.AsNoTracking()
            .Where(a => a.TaskId == taskId && a.Kind == kind)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }
}
