using System.Text.Json.Serialization;
using Aidw.Domain.Patches;

namespace Aidw.Domain.Contracts;

/// <summary>Versioned agent contracts (v1). Every message carries the project, task, attempt and snapshot it belongs to.</summary>
public abstract record AgentMessage
{
    public const string CurrentVersion = "v1";
    public required Projects.ProjectId ProjectId { get; init; }
    public required Guid TaskId { get; init; }
    public required int Attempt { get; init; }
    public required string SnapshotSha { get; init; }
    public string ContractVersion { get; init; } = CurrentVersion;
}

[JsonConverter(typeof(JsonStringEnumConverter<Complexity>))]
public enum Complexity { Low, Medium, High }

[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity { Critical, Major, Minor }

[JsonConverter(typeof(JsonStringEnumConverter<FindingCategory>))]
public enum FindingCategory { Bug, Security, Performance, Maintainability, Style }

[JsonConverter(typeof(JsonStringEnumConverter<FailureCategory>))]
public enum FailureCategory { Build, Assertion, Exception, Timeout }

[JsonConverter(typeof(JsonStringEnumConverter<FeedbackSource>))]
public enum FeedbackSource { Tests, Review, Human }

[JsonConverter(typeof(JsonStringEnumConverter<TestRequestMode>))]
public enum TestRequestMode { WriteTests, AnalyzeFailure }

// Planner
public sealed record PlanRequest : AgentMessage
{
    public required string Request { get; init; }
    public required Guid ContextPackId { get; init; }
    public string? PreviousPlanFeedback { get; init; }
}

public sealed record PlanStep(int Order, string Description);
public sealed record PlanFileChange(string Path, [property: JsonConverter(typeof(JsonStringEnumConverter<FileChange>))] FileChange Change, string Reason);
public sealed record PlanMigration(string Name, string Reason);

public sealed record Plan : AgentMessage
{
    public required string Summary { get; init; }
    public required IReadOnlyList<PlanStep> Steps { get; init; }
    public required IReadOnlyList<PlanFileChange> Files { get; init; }
    public IReadOnlyList<PlanMigration> Migrations { get; init; } = [];
    public IReadOnlyList<string> Risks { get; init; } = [];
    public required string TestStrategy { get; init; }
    public required Complexity Complexity { get; init; }
}

// Coder
public sealed record Feedback(FeedbackSource Source, string Details);

public sealed record CodeRequest : AgentMessage
{
    public required Guid PlanArtifactId { get; init; }
    public required Guid ContextPackId { get; init; }
    public Feedback? Feedback { get; init; }
}

public sealed record ChangeSet : AgentMessage
{
    public required IReadOnlyList<ProposedPatch> Patches { get; init; }
    public string? Notes { get; init; }
}

// Tester
public sealed record TestRequest : AgentMessage
{
    public required Guid ChangeSetArtifactId { get; init; }
    public Guid? VisibleRunId { get; init; }
    public required TestRequestMode Mode { get; init; }
}

public sealed record FailureAnalysis(FailureCategory Category, string RootCause, string SuggestedFix, IReadOnlyList<string> Files);

public sealed record TestReport : AgentMessage
{
    public IReadOnlyList<ProposedPatch> NewTestPatches { get; init; } = [];
    public FailureAnalysis? Analysis { get; init; }
}

// Reviewer
public sealed record ReviewRequest : AgentMessage
{
    public required Guid FinalDiffArtifactId { get; init; }
    public required Guid PlanArtifactId { get; init; }
    public required Guid CandidateRunId { get; init; }
}

public sealed record ReviewFindingDto(Severity Severity, FindingCategory Category, string Path, int Line, string Message, string? Suggestion);

public sealed record ReviewReport : AgentMessage
{
    public IReadOnlyList<ReviewFindingDto> Findings { get; init; } = [];
    [JsonIgnore] public bool HasCritical => Findings.Any(f => f.Severity == Severity.Critical);
}
