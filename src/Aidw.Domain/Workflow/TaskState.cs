namespace Aidw.Domain.Workflow;

/// <summary>Every state a task can be in. See "Workflow state machine" in the v2.0 specification.</summary>
public enum TaskState
{
    Queued,
    PreparingBaseline,
    Planning,
    AwaitingPlanApproval,
    Coding,
    AwaitingDiffApproval,
    Testing,
    Reviewing,
    AwaitingPrApproval,
    Publishing,
    Completed,
    RolledBack,
    Failed,
    Cancelled,
}

/// <summary>Why a task ended in Failed or Cancelled.</summary>
public enum EndReason
{
    None,
    // Failed
    BaselineBuildFailed,
    PolicyViolation,
    AttemptsExhausted,
    BudgetExceeded,
    Timeout,
    StepFailed,
    // Cancelled
    UserCancelled,
    PlanRejected,
    ApprovalExpired,
}

public enum TaskMode
{
    Interactive,
    Benchmark,
}

public enum ApprovalGate
{
    Plan,
    Diff,
    PullRequest,
}

public static class TaskStates
{
    public static bool IsTerminal(TaskState s) =>
        s is TaskState.Completed or TaskState.RolledBack or TaskState.Failed or TaskState.Cancelled;

    /// <summary>Active states hold a lease and consume active time. Completed is terminal but can still be rolled back.</summary>
    public static bool IsActive(TaskState s) => !IsTerminal(s) && !IsAwaitingApproval(s);

    public static bool IsAwaitingApproval(TaskState s) =>
        s is TaskState.AwaitingPlanApproval or TaskState.AwaitingDiffApproval or TaskState.AwaitingPrApproval;

    /// <summary>Not terminal: running or waiting for a person. Cancel, budget and timeout apply to these.</summary>
    public static bool IsOpen(TaskState s) => !IsTerminal(s);

    public static ApprovalGate? GateOf(TaskState s) => s switch
    {
        TaskState.AwaitingPlanApproval => ApprovalGate.Plan,
        TaskState.AwaitingDiffApproval => ApprovalGate.Diff,
        TaskState.AwaitingPrApproval => ApprovalGate.PullRequest,
        _ => null,
    };
}
