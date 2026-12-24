namespace Aidw.Domain.Policy;

public enum ActorKind
{
    Owner,
    Viewer,
    Planner,
    Coder,
    Tester,
    Reviewer,
    Orchestrator,
    Evaluator,
    /// <summary>Background jobs (recovery, expiry) and the benchmark auto-approval rule.</summary>
    System,
    /// <summary>Platform role: creates projects and manages members. Approves only when also acting as a project Owner.</summary>
    PlatformAdmin,
}

public enum PolicyAction
{
    ReadCode,
    ProposePlan,
    ProposePatch,
    ProposeTests,
    ProposeReview,
    WriteWorkspace,
    RunSandbox,
    GitCommit,
    GitPush,
    OpenPullRequest,
    Approve,
    CancelTask,
    RollbackTask,
    ReadHiddenTests,
    CallModel,
    ReadAudit,
    ConfigureRepositories,
    CreateProject,
    ManageMembers,
    ConfigureProject,
}

public enum PolicyOutcome
{
    Allow,
    Deny,
    RequireApproval,
}

public sealed record PolicyDecision(PolicyOutcome Outcome, string Rule, string? Detail = null)
{
    public bool IsAllowed => Outcome == PolicyOutcome.Allow;
    public static PolicyDecision Allow(string rule) => new(PolicyOutcome.Allow, rule);
    public static PolicyDecision Deny(string rule, string? detail = null) => new(PolicyOutcome.Deny, rule, detail);
    public static PolicyDecision NeedsApproval(string rule, string? detail = null) => new(PolicyOutcome.RequireApproval, rule, detail);
}

/// <summary>Facts about the request that rules may need. Everything is optional; rules deny when a fact they need is missing.</summary>
public sealed record PolicyContext
{
    /// <summary>The project the actor is working in (the request or job scope).</summary>
    public Projects.ProjectId? ScopeProjectId { get; init; }
    /// <summary>The project that owns the resource being acted on.</summary>
    public Projects.ProjectId? ResourceProjectId { get; init; }
    public string? Path { get; init; }
    /// <summary>Project-specific deny patterns from ProjectSettings, added to the built-in deny list.</summary>
    public IReadOnlyList<string> ExtraDenyPatterns { get; init; } = [];
    public Workflow.TaskMode? Mode { get; init; }
    public bool IsBenchmarkFixture { get; init; }
    /// <summary>True when an approval bound to the current artifact hash exists.</summary>
    public bool HasMatchingApproval { get; init; }
    public Workflow.ApprovalGate? Gate { get; init; }

    public static readonly PolicyContext Empty = new();
}
