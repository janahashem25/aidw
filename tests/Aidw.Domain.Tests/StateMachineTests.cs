using Aidw.Domain.Workflow;

namespace Aidw.Domain.Tests;

public class StateMachineTests
{
    private static TaskFacts Apply(TaskFacts f, TransitionDecision d) => new(d.To, d.NewAttempt, d.NewReplans, d.NewCriticalFixUsed);

    [Fact]
    public void Happy_path_reaches_completed_and_can_roll_back()
    {
        var f = new TaskFacts(TaskState.Queued, 0, 0, false);
        Trigger[] path =
        [
            Trigger.Start, Trigger.BaselineReady, Trigger.PlanProduced, Trigger.Approve, Trigger.PatchesValid,
            Trigger.Approve, Trigger.TestsPassed, Trigger.ReviewClean, Trigger.Approve, Trigger.Published, Trigger.Rollback,
        ];
        foreach (var t in path)
        {
            var d = StateMachine.Decide(f, t);
            Assert.True(d.Allowed, $"{t} should be allowed in {f.State}: {d.Error}");
            f = Apply(f, d);
        }
        Assert.Equal(TaskState.RolledBack, f.State);
        Assert.Equal(1, f.Attempt);
    }

    [Fact]
    public void Plan_approval_starts_attempt_one()
    {
        var d = StateMachine.Decide(new(TaskState.AwaitingPlanApproval, 0, 0, false), Trigger.Approve);
        Assert.Equal(TaskState.Coding, d.To);
        Assert.Equal(1, d.NewAttempt);
    }

    [Theory]
    [InlineData(TaskState.Testing, Trigger.TestsFailed)]
    [InlineData(TaskState.AwaitingDiffApproval, Trigger.Reject)]
    [InlineData(TaskState.AwaitingPrApproval, Trigger.Reject)]
    public void Going_back_to_coding_spends_an_attempt(TaskState from, Trigger trigger)
    {
        var d = StateMachine.Decide(new(from, 1, 0, false), trigger);
        Assert.Equal(TaskState.Coding, d.To);
        Assert.Equal(2, d.NewAttempt);
    }

    [Fact]
    public void Third_failed_attempt_ends_in_attempts_exhausted()
    {
        var d = StateMachine.Decide(new(TaskState.Testing, 3, 0, false), Trigger.TestsFailed);
        Assert.Equal(TaskState.Failed, d.To);
        Assert.Equal(EndReason.AttemptsExhausted, d.Reason);
    }

    [Fact]
    public void Two_replans_are_allowed_then_the_plan_is_rejected()
    {
        Assert.Equal(TaskState.Planning, StateMachine.Decide(new(TaskState.AwaitingPlanApproval, 0, 1, false), Trigger.Reject).To);
        var d = StateMachine.Decide(new(TaskState.AwaitingPlanApproval, 0, 2, false), Trigger.Reject);
        Assert.Equal(TaskState.Cancelled, d.To);
        Assert.Equal(EndReason.PlanRejected, d.Reason);
    }

    [Fact]
    public void Critical_review_finding_returns_to_coding_only_once()
    {
        var first = StateMachine.Decide(new(TaskState.Reviewing, 1, 0, false), Trigger.ReviewCritical);
        Assert.Equal(TaskState.Coding, first.To);
        Assert.True(first.NewCriticalFixUsed);

        var second = StateMachine.Decide(new(TaskState.Reviewing, 2, 0, true), Trigger.ReviewCritical);
        Assert.Equal(TaskState.AwaitingPrApproval, second.To);
    }

    [Theory]
    [InlineData(TaskState.Queued)]
    [InlineData(TaskState.Coding)]
    [InlineData(TaskState.AwaitingDiffApproval)]
    [InlineData(TaskState.Publishing)]
    public void Cancel_works_from_any_open_state(TaskState s)
    {
        var d = StateMachine.Decide(new(s, 1, 0, false), Trigger.Cancel);
        Assert.Equal(TaskState.Cancelled, d.To);
        Assert.Equal(EndReason.UserCancelled, d.Reason);
    }

    [Theory]
    [InlineData(TaskState.Completed)]
    [InlineData(TaskState.Failed)]
    [InlineData(TaskState.Cancelled)]
    [InlineData(TaskState.RolledBack)]
    public void Terminal_states_cannot_be_cancelled(TaskState s) =>
        Assert.False(StateMachine.Decide(new(s, 1, 0, false), Trigger.Cancel).Allowed);

    [Fact]
    public void Approval_expiry_only_applies_to_approval_states()
    {
        Assert.Equal(EndReason.ApprovalExpired, StateMachine.Decide(new(TaskState.AwaitingDiffApproval, 1, 0, false), Trigger.ApprovalExpired).Reason);
        Assert.False(StateMachine.Decide(new(TaskState.Testing, 1, 0, false), Trigger.ApprovalExpired).Allowed);
    }

    [Fact]
    public void Step_failure_only_applies_to_active_states() =>
        Assert.False(StateMachine.Decide(new(TaskState.AwaitingPlanApproval, 0, 0, false), Trigger.StepFailed).Allowed);

    [Fact]
    public void Budget_exceeded_fails_the_task() =>
        Assert.Equal(EndReason.BudgetExceeded, StateMachine.Decide(new(TaskState.Coding, 1, 0, false), Trigger.BudgetExceeded).Reason);

    [Theory]
    [InlineData(TaskState.Coding, 1, 0, 2, 0)]
    [InlineData(TaskState.Planning, 0, 0, 0, 1)]
    public void A_failed_step_can_be_retried(TaskState failedIn, int attempt, int replans, int newAttempt, int newReplans)
    {
        var d = StateMachine.Decide(new(TaskState.Failed, attempt, replans, false, failedIn, EndReason.StepFailed), Trigger.Retry);
        Assert.Equal(failedIn, d.To);
        Assert.Equal((newAttempt, newReplans), (d.NewAttempt, d.NewReplans));
    }

    [Theory]
    [InlineData(TaskState.Coding, EndReason.StepFailed, 3, 0)]
    [InlineData(TaskState.Planning, EndReason.StepFailed, 0, 2)]
    [InlineData(TaskState.Coding, EndReason.PolicyViolation, 1, 0)]
    [InlineData(TaskState.Coding, EndReason.BudgetExceeded, 1, 0)]
    [InlineData(TaskState.Testing, EndReason.StepFailed, 1, 0)]
    public void Retry_is_limited(TaskState failedIn, EndReason reason, int attempt, int replans) =>
        Assert.False(StateMachine.Decide(new(TaskState.Failed, attempt, replans, false, failedIn, reason), Trigger.Retry).Allowed);

    [Fact]
    public void Unknown_trigger_for_state_is_denied() =>
        Assert.False(StateMachine.Decide(new(TaskState.Planning, 0, 0, false), Trigger.Approve).Allowed);
}
