using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Domain.Workflow;

namespace Aidw.Infrastructure.Persistence;

// Persistence entities for Phase 1. Every project-owned entity implements IProjectOwned and
// is protected by a query filter, a composite foreign key to its parent and row-level security.
// Code-index, benchmark and evaluation tables are added in Phase 2 and Phase 5.

public sealed class User
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public long GitHubUserId { get; set; }
    public string Login { get; set; } = "";
    public string? Name { get; set; }
    public PlatformRole PlatformRole { get; set; } = PlatformRole.Member;
    public bool IsAllowed { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Project
{
    public ProjectId Id { get; set; } = ProjectId.New();
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public ProjectStatus Status { get; set; } = ProjectStatus.Active;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProjectMember : IProjectOwned
{
    public ProjectId ProjectId { get; set; }
    public Guid UserId { get; set; }
    public ProjectRole Role { get; set; }
    public Guid AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProjectSettingsRow : IProjectOwned
{
    public ProjectId ProjectId { get; set; }
    public int Version { get; set; } = 1;
    /// <summary>The Domain <see cref="ProjectSettings"/> record, stored as JSON.</summary>
    public ProjectSettings Settings { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ProjectUsage : IProjectOwned
{
    public ProjectId ProjectId { get; set; }
    /// <summary>First day of the month, UTC.</summary>
    public DateOnly Month { get; set; }
    public long TokensIn { get; set; }
    public long TokensOut { get; set; }
    public decimal CostUsd { get; set; }
}

public sealed class RepositoryRow : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public long InstallationId { get; set; }
    public long GitHubRepositoryId { get; set; }
    public string Owner { get; set; } = "";
    public string Name { get; set; } = "";
    public string DefaultBranch { get; set; } = "main";
    public bool IsBenchmarkFixture { get; set; }
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum SnapshotStatus { Pending, Indexing, Ready, Failed }

public sealed class RepoSnapshot : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid RepositoryId { get; set; }
    public string CommitSha { get; set; } = "";
    public SnapshotStatus Status { get; set; } = SnapshotStatus.Pending;
    public DateTimeOffset? IndexedAt { get; set; }
}

public sealed class DevTask : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid RepositoryId { get; set; }
    public Guid? BaseSnapshotId { get; set; }
    public string? BaseSha { get; set; }
    public TaskMode Mode { get; set; } = TaskMode.Interactive;
    public string Title { get; set; } = "";
    public string Request { get; set; } = "";

    public TaskState State { get; set; } = TaskState.Queued;
    public EndReason EndReason { get; set; } = EndReason.None;
    public int Attempt { get; set; }
    public int Replans { get; set; }
    public bool CriticalFixUsed { get; set; }
    /// <summary>Optimistic concurrency: every state change increments it.</summary>
    public int Version { get; set; }

    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public bool CancelRequested { get; set; }

    public long TokenBudget { get; set; }
    public decimal CostBudgetUsd { get; set; }
    public long TokensUsed { get; set; }
    public decimal CostUsedUsd { get; set; }
    public int ActiveSeconds { get; set; }

    public string? Branch { get; set; }
    public int? PrNumber { get; set; }
    public string? FinalCommitSha { get; set; }

    public Guid CreatedBy { get; set; }
    /// <summary>The Idempotency-Key header of the request that created the task; repeated requests return the same task.</summary>
    public string? CreateIdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>When the task entered its current state; used for approval expiry and queue order.</summary>
    public DateTimeOffset StateEnteredAt { get; set; } = DateTimeOffset.UtcNow;

    public TaskFacts Facts => new(State, Attempt, Replans, CriticalFixUsed);
}

public sealed class TaskTransition : IProjectOwned
{
    public long Id { get; set; }
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public TaskState? FromState { get; set; }
    public TaskState ToState { get; set; }
    public Trigger Trigger { get; set; }
    public string Actor { get; set; } = "";
    public EndReason EndReason { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public enum StepOutcome { Succeeded, Failed }

public sealed class StepResult : IProjectOwned
{
    public string IdempotencyKey { get; set; } = "";
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public TaskState State { get; set; }
    public int Attempt { get; set; }
    public StepOutcome Outcome { get; set; }
    public Trigger ResultTrigger { get; set; }
    public string? ResultJson { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public enum ArtifactKind { ContextPack, Plan, ChangeSet, TestReport, ReviewReport }

public sealed class Artifact : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public ArtifactKind Kind { get; set; }
    public int Attempt { get; set; }
    public string ContentHash { get; set; } = "";
    public string ContentJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum ApprovalDecision { Approved, Rejected }

public sealed class Approval : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public Guid ArtifactId { get; set; }
    public string ArtifactHash { get; set; } = "";
    public ApprovalGate Gate { get; set; }
    public ApprovalDecision Decision { get; set; }
    public string? Comment { get; set; }
    /// <summary>Null when the benchmark auto-approval rule decided.</summary>
    public Guid? UserId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public enum AgentRunStatus { Succeeded, Failed, Repaired }

public sealed class AgentRun : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public ActorKind Agent { get; set; }
    public int Attempt { get; set; }
    public string Model { get; set; } = "";
    public string PromptVersionHash { get; set; } = "";
    public Guid? OutputArtifactId { get; set; }
    public AgentRunStatus Status { get; set; }
    public long TokensIn { get; set; }
    public long TokensOut { get; set; }
    public decimal CostUsd { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
}

public sealed class ToolCall : IProjectOwned
{
    public long Id { get; set; }
    public ProjectId ProjectId { get; set; }
    public Guid AgentRunId { get; set; }
    public string Tool { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string ResultSummary { get; set; } = "";
    public PolicyOutcome PolicyDecision { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public enum SandboxRunKind { Index, Baseline, Candidate, Evaluation }

public sealed class SandboxRun : IProjectOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public ProjectId ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public SandboxRunKind Kind { get; set; }
    public int Attempt { get; set; }
    public string CommitSha { get; set; } = "";
    public string ImageDigest { get; set; } = "";
    public string Command { get; set; } = "";
    public bool BuildSucceeded { get; set; }
    public int ExitCode { get; set; }
    public bool TimedOut { get; set; }
    public long DurationMs { get; set; }
    public DateTimeOffset StartedAt { get; set; }
}

public sealed class TestResultRow : IProjectOwned
{
    public long Id { get; set; }
    public ProjectId ProjectId { get; set; }
    public Guid SandboxRunId { get; set; }
    public string TestName { get; set; } = "";
    public Domain.Testing.TestOutcome Outcome { get; set; }
    public Domain.Testing.TestClassification? Classification { get; set; }
    public bool Hidden { get; set; }
    public long DurationMs { get; set; }
    public string? Message { get; set; }
}

public sealed class ReviewFindingRow : IProjectOwned
{
    public long Id { get; set; }
    public ProjectId ProjectId { get; set; }
    public Guid ArtifactId { get; set; }
    public Domain.Contracts.Severity Severity { get; set; }
    public Domain.Contracts.FindingCategory Category { get; set; }
    public string FilePath { get; set; } = "";
    public int Line { get; set; }
    public string Message { get; set; } = "";
}

public sealed class AuditEvent
{
    public long Id { get; set; }
    /// <summary>Null for platform events (sign-in, project creation).</summary>
    public ProjectId? ProjectId { get; set; }
    /// <summary>"platform" or the project ID; each chain has its own sequence.</summary>
    public string ChainKey { get; set; } = "";
    public long Seq { get; set; }
    public DateTimeOffset At { get; set; }
    public string ActorType { get; set; } = "";
    public string? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public string? Decision { get; set; }
    public string? PolicyRule { get; set; }
    public string? Detail { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
