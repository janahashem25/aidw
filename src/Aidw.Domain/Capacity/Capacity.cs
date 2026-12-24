using Aidw.Domain.Projects;

namespace Aidw.Domain.Capacity;

/// <summary>Platform-wide limits, set from available infrastructure. There is no limit on the number of projects.</summary>
public sealed record PlatformLimits(int MaxActiveWorkflows, int MaxConcurrentAiCalls, int MaxConcurrentSandboxes)
{
    public static readonly PlatformLimits Default = new(8, 6, 4);
}

/// <summary>A task waiting in Queued, as the admission scheduler sees it.</summary>
public sealed record QueuedTask(Guid TaskId, ProjectId ProjectId, DateTimeOffset QueuedAt);

/// <summary>Current number of active workflows, platform-wide and per project.</summary>
public sealed record ActiveCounts(int Platform, IReadOnlyDictionary<ProjectId, int> PerProject)
{
    public int For(ProjectId p) => PerProject.TryGetValue(p, out var n) ? n : 0;
}

/// <summary>
/// Decides which queued tasks may start, without letting one busy project starve the others:
/// round-robin across projects, oldest task first within a project, inside platform and project limits.
/// </summary>
public static class AdmissionScheduler
{
    public static IReadOnlyList<QueuedTask> PickAdmissible(
        IReadOnlyList<QueuedTask> queued,
        ActiveCounts active,
        PlatformLimits platform,
        Func<ProjectId, int> projectMaxActive)
    {
        var freePlatform = platform.MaxActiveWorkflows - active.Platform;
        if (freePlatform <= 0 || queued.Count == 0) return [];

        // Projects ordered by their oldest waiting task, so the project that has waited longest goes first in each round.
        var byProject = queued
            .GroupBy(q => q.ProjectId)
            .Select(g => (Project: g.Key, Tasks: new Queue<QueuedTask>(g.OrderBy(t => t.QueuedAt).ThenBy(t => t.TaskId))))
            .OrderBy(x => x.Tasks.Peek().QueuedAt)
            .ToList();

        var freePerProject = byProject.ToDictionary(x => x.Project, x => projectMaxActive(x.Project) - active.For(x.Project));
        var picked = new List<QueuedTask>();

        bool progress;
        do
        {
            progress = false;
            foreach (var (project, tasks) in byProject)
            {
                if (picked.Count >= freePlatform) return picked;
                if (tasks.Count == 0 || freePerProject[project] <= 0) continue;
                picked.Add(tasks.Dequeue());
                freePerProject[project]--;
                progress = true;
            }
        } while (progress);

        return picked;
    }
}
