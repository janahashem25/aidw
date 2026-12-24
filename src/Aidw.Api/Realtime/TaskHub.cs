using System.Collections.Concurrent;
using System.Text.Json;
using Aidw.Api.Auth;
using Aidw.Domain.Projects;
using Aidw.Infrastructure;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Aidw.Api.Realtime;

/// <summary>
/// Which connections joined which project group, and for which user, on this Api instance.
/// Used to revoke a user's access to one project group without touching their other groups.
/// </summary>
public sealed class ProjectGroupTracker
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<(Guid Project, Guid User), byte>> _byConnection = new();

    public void Add(string connectionId, Guid projectId, Guid userId) =>
        _byConnection.GetOrAdd(connectionId, _ => new())[(projectId, userId)] = 0;

    public void Remove(string connectionId, Guid projectId, Guid userId)
    {
        if (_byConnection.TryGetValue(connectionId, out var joined)) joined.TryRemove((projectId, userId), out _);
    }

    /// <summary>Forgets every user's join of one project on this connection (project archived).</summary>
    public void RemoveProject(string connectionId, Guid projectId)
    {
        if (!_byConnection.TryGetValue(connectionId, out var joined)) return;
        foreach (var key in joined.Keys.Where(k => k.Project == projectId).ToList()) joined.TryRemove(key, out _);
    }

    public void RemoveConnection(string connectionId) => _byConnection.TryRemove(connectionId, out _);

    /// <summary>Connections in a project group: for one user, or for everyone when <paramref name="userId"/> is null.</summary>
    public IReadOnlyList<string> ConnectionsFor(Guid projectId, Guid? userId) =>
        _byConnection
            .Where(c => c.Value.Keys.Any(k => k.Project == projectId && (userId is null || k.User == userId)))
            .Select(c => c.Key)
            .ToList();
}

/// <summary>
/// Notification-only hub at /hubs/tasks. Clients join a project's group after a membership check,
/// receive events (IDs and states only) and refetch data through REST.
/// </summary>
[Authorize]
public sealed class TaskHub(AidwDbContext db, IProjectScope scope, ProjectGroupTracker tracker) : Hub
{
    public const string AccessRevoked = "ProjectAccessRevoked";

    public static string ProjectGroup(Guid projectId) => $"project:{projectId:N}";

    public async Task JoinProject(Guid projectId)
    {
        var user = await CurrentUser.LoadAsync(Context.GetHttpContext()!);
        if (user is null) throw new HubException("Not signed in.");

        var id = new ProjectId(projectId);
        var active = await db.Projects.AsNoTracking().AnyAsync(p => p.Id == id && p.Status == ProjectStatus.Active);
        if (!active) throw new HubException("Project not found.");

        // A fresh DI scope per hub call: enter the project, then check membership under its scope.
        scope.Enter(id);
        var isMember = await db.ProjectMembers.AsNoTracking().AnyAsync(m => m.UserId == user.Id);
        if (!isMember) throw new HubException("Project not found.");

        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
        tracker.Add(Context.ConnectionId, projectId, user.Id);
    }

    public async Task LeaveProject(Guid projectId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
        var user = await CurrentUser.LoadAsync(Context.GetHttpContext()!);
        if (user is not null) tracker.Remove(Context.ConnectionId, projectId, user.Id);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        tracker.RemoveConnection(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Listens to PostgreSQL NOTIFY on the platform pool. Normal events go to their project's group only.
/// MembershipChanged events are not forwarded: they remove the affected connections from that one project group.
/// </summary>
public sealed class EventRelay(
    [FromKeyedServices(PlatformDataSources.PlatformKey)] NpgsqlDataSource dataSource,
    IHubContext<TaskHub> hub,
    ProjectGroupTracker tracker,
    ILogger<EventRelay> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await dataSource.OpenConnectionAsync(stoppingToken);
                conn.Notification += (_, e) =>
                {
                    TaskEvent? ev;
                    try { ev = JsonSerializer.Deserialize<TaskEvent>(e.Payload, AidwDbContext.JsonOptions); }
                    catch (JsonException) { return; }
                    if (ev is null) return;
                    _ = ev.Type == TaskEvent.MembershipChanged
                        ? RevokeAsync(ev, stoppingToken)
                        : hub.Clients.Group(TaskHub.ProjectGroup(ev.ProjectId)).SendAsync(ev.Type, ev, stoppingToken);
                };
                await using (var cmd = new NpgsqlCommand($"LISTEN {PgNotifyEventPublisher.Channel}", conn))
                    await cmd.ExecuteNonQueryAsync(stoppingToken);
                log.LogInformation("Listening for workflow events.");
                while (!stoppingToken.IsCancellationRequested)
                    await conn.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Event listener lost its connection; reconnecting in 5 seconds.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task RevokeAsync(TaskEvent ev, CancellationToken ct)
    {
        try
        {
            var group = TaskHub.ProjectGroup(ev.ProjectId);
            foreach (var connectionId in tracker.ConnectionsFor(ev.ProjectId, ev.UserId))
            {
                await hub.Groups.RemoveFromGroupAsync(connectionId, group, ct);
                await hub.Clients.Client(connectionId).SendAsync(TaskHub.AccessRevoked,
                    new { projectId = ev.ProjectId, reason = ev.Reason }, ct);
                if (ev.UserId is { } user) tracker.Remove(connectionId, ev.ProjectId, user);
                else tracker.RemoveProject(connectionId, ev.ProjectId);
                log.LogInformation("Revoked project {ProjectId} events for connection {ConnectionId} ({Reason}).", ev.ProjectId, connectionId, ev.Reason);
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Failed to revoke SignalR access for project {ProjectId}.", ev.ProjectId);
        }
    }
}
