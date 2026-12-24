using Aidw.Domain.Budgets;
using Aidw.Domain.Capacity;
using Aidw.Domain.Common;
using Aidw.Domain.Projects;
using Aidw.Domain.Testing;

namespace Aidw.Domain.Tests;

public class ProjectScopeTests
{
    [Fact]
    public void Reading_an_empty_scope_throws() =>
        Assert.Throws<ProjectScopeException>(() => new ProjectScope().Current);

    [Fact]
    public void A_scope_cannot_switch_projects()
    {
        var scope = new ProjectScope();
        scope.Enter(ProjectId.New());
        Assert.Throws<ProjectScopeException>(() => scope.Enter(ProjectId.New()));
    }

    [Fact]
    public void Entities_of_another_project_are_rejected()
    {
        var scope = new ProjectScope();
        scope.Enter(ProjectId.New());
        Assert.Throws<ProjectScopeException>(() => scope.EnsureOwned(new Owned(ProjectId.New())));
    }

    [Fact]
    public void Workspaces_are_separated_by_project()
    {
        var task = Guid.NewGuid();
        Assert.NotEqual(ProjectPaths.TaskWorkspace(ProjectId.New(), task), ProjectPaths.TaskWorkspace(ProjectId.New(), task));
    }

    private sealed record Owned(ProjectId ProjectId) : IProjectOwned;
}

public class AdmissionSchedulerTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-17T08:00:00Z");

    [Fact]
    public void Busy_project_does_not_starve_others()
    {
        var a = ProjectId.New();
        var b = ProjectId.New();
        var queued = new List<QueuedTask>
        {
            new(Guid.NewGuid(), a, T0), new(Guid.NewGuid(), a, T0.AddMinutes(1)), new(Guid.NewGuid(), a, T0.AddMinutes(2)),
            new(Guid.NewGuid(), b, T0.AddMinutes(5)),
        };
        var picked = AdmissionScheduler.PickAdmissible(queued, new ActiveCounts(0, new Dictionary<ProjectId, int>()), new PlatformLimits(2, 6, 4), _ => 2);
        Assert.Equal(2, picked.Count);
        Assert.Contains(picked, x => x.ProjectId == a);
        Assert.Contains(picked, x => x.ProjectId == b);
    }

    [Fact]
    public void Platform_and_project_limits_are_respected()
    {
        var a = ProjectId.New();
        var queued = Enumerable.Range(0, 5).Select(i => new QueuedTask(Guid.NewGuid(), a, T0.AddMinutes(i))).ToList();
        var picked = AdmissionScheduler.PickAdmissible(queued, new ActiveCounts(1, new Dictionary<ProjectId, int> { [a] = 1 }), new PlatformLimits(8, 6, 4), _ => 2);
        Assert.Single(picked);
        Assert.Equal(queued[0].TaskId, picked[0].TaskId);
    }

    [Fact]
    public void Nothing_starts_when_the_platform_is_full() =>
        Assert.Empty(AdmissionScheduler.PickAdmissible([new(Guid.NewGuid(), ProjectId.New(), T0)],
            new ActiveCounts(8, new Dictionary<ProjectId, int>()), PlatformLimits.Default, _ => 2));
}

public class BudgetTests
{
    private static readonly ModelPrice Price = new("test", 3m, 15m);
    private static readonly BudgetUsage Fresh = new(0, 0, TimeSpan.Zero);

    [Fact]
    public void Worst_case_cost_is_checked_before_the_call()
    {
        var used = new BudgetUsage(0, 2.9m, TimeSpan.Zero);
        Assert.Equal(BudgetCheck.CostExceeded, BudgetGuard.CanCall(BudgetLimits.Default, used, Price, 1000));
    }

    [Fact]
    public void Project_monthly_budget_is_checked_with_the_task_budget()
    {
        Assert.Equal(BudgetCheck.ProjectMonthlyCostExceeded, BudgetGuard.CanCall(BudgetLimits.Default, Fresh, new ProjectMonthUsage(99.9m, 100m), Price, 1000));
        Assert.Equal(BudgetCheck.Ok, BudgetGuard.CanCall(BudgetLimits.Default, Fresh, new ProjectMonthUsage(1m, 100m), Price, 1000));
    }

    [Fact]
    public void Active_time_limit_stops_calls() =>
        Assert.Equal(BudgetCheck.TimeExceeded, BudgetGuard.CanCall(BudgetLimits.Default, new BudgetUsage(0, 0, TimeSpan.FromMinutes(91)), Price, 10));
}

public class HashingTests
{
    [Fact]
    public void Patch_set_hash_ignores_order() =>
        Assert.Equal(
            Hashing.PatchSetHash([("b.cs", "x"), ("a.cs", "y")]),
            Hashing.PatchSetHash([("a.cs", "y"), ("b.cs", "x")]));

    [Fact]
    public void Audit_hash_depends_on_chain_and_previous_hash()
    {
        var at = DateTimeOffset.Parse("2026-12-22T10:00:00Z");
        var h1 = AuditChain.ComputeHash(AuditChain.Genesis, "p1", 1, at, "User", "u", "a", null, null, null, null);
        var h2 = AuditChain.ComputeHash(AuditChain.Genesis, "p2", 1, at, "User", "u", "a", null, null, null, null);
        var h3 = AuditChain.ComputeHash(h1, "p1", 1, at, "User", "u", "a", null, null, null, null);
        Assert.NotEqual(h1, h2);
        Assert.NotEqual(h1, h3);
    }

    [Fact]
    public void Idempotency_keys_include_the_project()
    {
        var task = Guid.NewGuid();
        Assert.NotEqual(
            IdempotencyKeys.Step(ProjectId.New(), task, Workflow.TaskState.Coding, 1, 0),
            IdempotencyKeys.Step(ProjectId.New(), task, Workflow.TaskState.Coding, 1, 0));
    }
}

public class TestClassifierTests
{
    [Fact]
    public void Candidate_is_compared_with_double_baseline()
    {
        var b1 = new Dictionary<string, TestOutcome> { ["A"] = TestOutcome.Passed, ["B"] = TestOutcome.Failed, ["C"] = TestOutcome.Passed, ["F"] = TestOutcome.Passed, ["G"] = TestOutcome.Passed };
        var b2 = new Dictionary<string, TestOutcome>(b1) { ["F"] = TestOutcome.Failed };
        var candidate = new Dictionary<string, TestOutcome> { ["A"] = TestOutcome.Failed, ["B"] = TestOutcome.Failed, ["C"] = TestOutcome.Passed, ["F"] = TestOutcome.Failed, ["N"] = TestOutcome.Passed };

        var r = TestClassifier.Classify(b1, b2, candidate);

        Assert.Equal(TestClassification.Regression, r["A"]);
        Assert.Equal(TestClassification.PreExisting, r["B"]);
        Assert.Equal(TestClassification.Pass, r["C"]);
        Assert.Equal(TestClassification.Flaky, r["F"]);
        Assert.Equal(TestClassification.New, r["N"]);
        Assert.Equal(TestClassification.Regression, r["G"]); // passed at baseline, missing now
    }
}
