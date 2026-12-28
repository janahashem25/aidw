namespace Aidw.Domain.Workflow;

/// <summary>Events that can move a task. Raised by the Orchestrator, a person, or the recovery/expiry jobs.</summary>
public enum Trigger
{
    Start,
    BaselineReady,
    BaselineBuildFailed,
    PlanProduced,
    Approve,
    Reject,
    PatchesValid,
    PolicyViolation,
    TestsPassed,
    TestsFailed,
    ReviewClean,
    ReviewCritical,
    Published,
    Rollback,
    Cancel,
    ApprovalExpired,
    BudgetExceeded,
    Timeout,
    StepFailed,
    /// <summary>A person asks to run a failed step of the same task again.</summary>
    Retry,
}

/// <summary>The parts of a task the transition guards read.</summary>
public sealed record TaskFacts(
    TaskState State,
    int Attempt,
    int Replans,
    bool CriticalFixUsed,
    // Only read for a retry: the state the task failed in, and why.
    TaskState? FailedIn = null,
    EndReason Reason = EndReason.None);

/// <summary>Outcome of asking the state machine whether a trigger is allowed.</summary>
public sealed record TransitionDecision(
    bool Allowed,
    TaskState To,
    int NewAttempt,
    int NewReplans,
    bool NewCriticalFixUsed,
    EndReason Reason,
    string? Error)
{
    public static TransitionDecision Deny(TaskFacts f, string error) =>
        new(false, f.State, f.Attempt, f.Replans, f.CriticalFixUsed, EndReason.None, error);
}

/// <summary>
/// The transition table from the v2.0 specification, as pure code with no I/O.
/// The TransitionService persists what this returns, guarded by the task's Version column.
/// </summary>
public static class StateMachine
{
    public const int MaxCodingAttempts = 3;
    public const int MaxReplans = 2;

    public static TransitionDecision Decide(TaskFacts f, Trigger t)
    {
        // Rules that apply to every open state come first.
        if (TaskStates.IsOpen(f.State))
        {
            switch (t)
            {
                case Trigger.Cancel:
                    return End(f, TaskState.Cancelled, EndReason.UserCancelled);
                case Trigger.BudgetExceeded:
                    return End(f, TaskState.Failed, EndReason.BudgetExceeded);
                case Trigger.Timeout:
                    return End(f, TaskState.Failed, EndReason.Timeout);
                case Trigger.StepFailed when TaskStates.IsActive(f.State):
                    return End(f, TaskState.Failed, EndReason.StepFailed);
                case Trigger.ApprovalExpired when TaskStates.IsAwaitingApproval(f.State):
                    return End(f, TaskState.Cancelled, EndReason.ApprovalExpired);
            }
        }

        return (f.State, t) switch
        {
            (TaskState.Queued, Trigger.Start) => Go(f, TaskState.PreparingBaseline),

            (TaskState.PreparingBaseline, Trigger.BaselineReady) => Go(f, TaskState.Planning),
            (TaskState.PreparingBaseline, Trigger.BaselineBuildFailed) => End(f, TaskState.Failed, EndReason.BaselineBuildFailed),

            (TaskState.Planning, Trigger.PlanProduced) => Go(f, TaskState.AwaitingPlanApproval),

            (TaskState.AwaitingPlanApproval, Trigger.Approve) => Go(f with { Attempt = 1 }, TaskState.Coding),
            (TaskState.AwaitingPlanApproval, Trigger.Reject) => f.Replans < MaxReplans
                ? Go(f with { Replans = f.Replans + 1 }, TaskState.Planning)
                : End(f, TaskState.Cancelled, EndReason.PlanRejected),

            (TaskState.Coding, Trigger.PatchesValid) => Go(f, TaskState.AwaitingDiffApproval),
            (TaskState.Coding, Trigger.PolicyViolation) => End(f, TaskState.Failed, EndReason.PolicyViolation),

            (TaskState.AwaitingDiffApproval, Trigger.Approve) => Go(f, TaskState.Testing),
            (TaskState.AwaitingDiffApproval, Trigger.Reject) => BackToCoding(f),

            (TaskState.Testing, Trigger.TestsPassed) => Go(f, TaskState.Reviewing),
            (TaskState.Testing, Trigger.TestsFailed) => BackToCoding(f),

            (TaskState.Reviewing, Trigger.ReviewClean) => Go(f, TaskState.AwaitingPrApproval),
            // A critical finding goes back to Coding only once; after that the developer decides at PR approval.
            (TaskState.Reviewing, Trigger.ReviewCritical) => f.CriticalFixUsed
                ? Go(f, TaskState.AwaitingPrApproval)
                : BackToCoding(f with { CriticalFixUsed = true }),

            (TaskState.AwaitingPrApproval, Trigger.Approve) => Go(f, TaskState.Publishing),
            (TaskState.AwaitingPrApproval, Trigger.Reject) => BackToCoding(f),

            (TaskState.Publishing, Trigger.Published) => Go(f, TaskState.Completed),

            (TaskState.Failed, Trigger.Retry) => Retry(f),

            (TaskState.Completed, Trigger.Rollback) => Go(f, TaskState.RolledBack),

            _ => TransitionDecision.Deny(f, $"Trigger {t} is not allowed in state {f.State}."),
        };
    }

    /// <summary>
    /// Only a step that failed can be run again, not a task stopped by policy, budget or time. A retry spends an
    /// attempt or a replan, so it stays limited and the step gets a new idempotency key.
    /// </summary>
    private static TransitionDecision Retry(TaskFacts f) => (f.Reason, f.FailedIn) switch
    {
        (EndReason.StepFailed, TaskState.Coding) when f.Attempt < MaxCodingAttempts => Go(f with { Attempt = f.Attempt + 1 }, TaskState.Coding),
        (EndReason.StepFailed, TaskState.Planning) when f.Replans < MaxReplans => Go(f with { Replans = f.Replans + 1 }, TaskState.Planning),
        (EndReason.StepFailed, TaskState.Coding or TaskState.Planning) => TransitionDecision.Deny(f, "This task has no retries left. Create a new task."),
        _ => TransitionDecision.Deny(f, "Only a failed planning or coding step can be retried."),
    };

    private static TransitionDecision BackToCoding(TaskFacts f) =>
        f.Attempt < MaxCodingAttempts
            ? Go(f with { Attempt = f.Attempt + 1 }, TaskState.Coding)
            : End(f, TaskState.Failed, EndReason.AttemptsExhausted);

    private static TransitionDecision Go(TaskFacts f, TaskState to) =>
        new(true, to, f.Attempt, f.Replans, f.CriticalFixUsed, EndReason.None, null);

    private static TransitionDecision End(TaskFacts f, TaskState to, EndReason reason) =>
        new(true, to, f.Attempt, f.Replans, f.CriticalFixUsed, reason, null);
}
