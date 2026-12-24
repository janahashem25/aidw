namespace Aidw.Domain.Projects;

/// <summary>Identity of a project. A strong type so a project ID can never be passed where a task or repository ID is expected.</summary>
public readonly record struct ProjectId(Guid Value)
{
    public static ProjectId New() => new(Guid.CreateVersion7());
    public static ProjectId Parse(string s) => new(Guid.Parse(s));
    public bool IsEmpty => Value == Guid.Empty;
    public override string ToString() => Value.ToString("D");
}

/// <summary>A user's role inside one project.</summary>
public enum ProjectRole
{
    Owner,
    Viewer,
}

/// <summary>A user's role on the platform. Admins create projects and manage members; they approve only where they are also a project Owner.</summary>
public enum PlatformRole
{
    Admin,
    Member,
}

public enum ProjectStatus
{
    Active,
    Archived,
}

/// <summary>Every entity that belongs to a project implements this. Infrastructure adds query filters and row-level security for these.</summary>
public interface IProjectOwned
{
    ProjectId ProjectId { get; }
}

/// <summary>Thrown when code touches project-owned data without a project scope, or with the wrong one.</summary>
public sealed class ProjectScopeException(string message) : InvalidOperationException(message);

/// <summary>The project the current request or job works in. Fails closed: reading it with no project set throws.</summary>
public interface IProjectScope
{
    bool HasProject { get; }

    /// <summary>The current project. Throws <see cref="ProjectScopeException"/> when none is set.</summary>
    ProjectId Current { get; }

    /// <summary>Sets the project for this scope. A scope can be set once; switching projects inside one scope throws.</summary>
    void Enter(ProjectId projectId);

    /// <summary>Throws unless the entity belongs to the current project.</summary>
    void EnsureOwned(IProjectOwned entity);
}

/// <summary>Default implementation, registered once per request and once per job.</summary>
public sealed class ProjectScope : IProjectScope
{
    private ProjectId? _current;

    public bool HasProject => _current is not null;

    public ProjectId Current => _current ?? throw new ProjectScopeException(
        "No project scope is set. Project-owned data can only be used inside a project scope.");

    public void Enter(ProjectId projectId)
    {
        if (projectId.IsEmpty) throw new ProjectScopeException("Project ID is empty.");
        if (_current is { } existing && existing != projectId)
            throw new ProjectScopeException($"Scope is already set to project {existing}; it cannot switch to {projectId}.");
        _current = projectId;
    }

    public void EnsureOwned(IProjectOwned entity)
    {
        if (entity.ProjectId != Current)
            throw new ProjectScopeException($"Entity belongs to project {entity.ProjectId}, not to the current project {Current}.");
    }
}

/// <summary>Per-project configuration. Defaults follow "Capacity and concurrency" in the v2.1 specification.</summary>
public sealed record ProjectSettings
{
    public string ModelProvider { get; init; } = "Anthropic";
    public string Model { get; init; } = "claude-sonnet";
    public long TaskTokenBudget { get; init; } = 600_000;
    public decimal TaskCostBudgetUsd { get; init; } = 3.00m;
    public decimal MonthlyCostBudgetUsd { get; init; } = 100m;
    public int MaxActiveWorkflows { get; init; } = 2;
    public int MaxConcurrentAiCalls { get; init; } = 2;
    public int ApprovalExpiryDays { get; init; } = 7;
    public IReadOnlyList<string> ExtraDenyPatterns { get; init; } = [];
}

/// <summary>Where a project's files live in the sandbox. One volume per task, one NuGet cache per project, nothing shared between projects.</summary>
public static class ProjectPaths
{
    public static string TaskWorkspace(ProjectId projectId, Guid taskId) => $"/work/{projectId.Value:N}/{taskId:N}";
    public static string TaskVolumeName(ProjectId projectId, Guid taskId) => $"aidw-ws-{projectId.Value:N}-{taskId:N}";
    public static string NuGetCacheVolumeName(ProjectId projectId) => $"aidw-nuget-{projectId.Value:N}";

    public static IReadOnlyDictionary<string, string> ContainerLabels(ProjectId projectId, Guid taskId, string step) =>
        new Dictionary<string, string>
        {
            ["aidw.project"] = projectId.ToString(),
            ["aidw.task"] = taskId.ToString("D"),
            ["aidw.step"] = step,
        };
}
