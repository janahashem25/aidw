using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Domain.Workflow;

namespace Aidw.Domain.Tests;

public class PolicyEngineTests
{
    private readonly PolicyEngine _engine = new();
    private static readonly ProjectId A = ProjectId.New();
    private static readonly ProjectId B = ProjectId.New();
    private static readonly PolicyContext InA = new() { ScopeProjectId = A };

    private PolicyDecision Eval(ActorKind actor, PolicyAction action, PolicyContext ctx) => _engine.Evaluate(actor, action, ctx);

    [Fact]
    public void Project_actions_without_scope_are_denied()
    {
        var d = Eval(ActorKind.Owner, PolicyAction.Approve, PolicyContext.Empty);
        Assert.False(d.IsAllowed);
        Assert.Equal("project.scope-required", d.Rule);
    }

    [Fact]
    public void Resources_of_another_project_are_denied_for_every_actor()
    {
        foreach (var actor in Enum.GetValues<ActorKind>())
        {
            var d = Eval(actor, PolicyAction.ReadCode, InA with { ResourceProjectId = B });
            Assert.False(d.IsAllowed);
            Assert.Equal("project.scope", d.Rule);
        }
    }

    [Fact]
    public void Owner_can_approve_in_own_project() =>
        Assert.True(Eval(ActorKind.Owner, PolicyAction.Approve, InA with { ResourceProjectId = A }).IsAllowed);

    [Fact]
    public void Viewer_cannot_approve() => Assert.False(Eval(ActorKind.Viewer, PolicyAction.Approve, InA).IsAllowed);

    [Fact]
    public void Only_platform_admin_creates_projects()
    {
        Assert.True(Eval(ActorKind.PlatformAdmin, PolicyAction.CreateProject, PolicyContext.Empty).IsAllowed);
        Assert.False(Eval(ActorKind.Owner, PolicyAction.CreateProject, PolicyContext.Empty).IsAllowed);
    }

    [Fact]
    public void Platform_admin_cannot_approve_as_admin() =>
        Assert.False(Eval(ActorKind.PlatformAdmin, PolicyAction.Approve, InA).IsAllowed);

    [Fact]
    public void Only_evaluator_reads_hidden_tests()
    {
        Assert.True(Eval(ActorKind.Evaluator, PolicyAction.ReadHiddenTests, InA).IsAllowed);
        foreach (var actor in new[] { ActorKind.Planner, ActorKind.Coder, ActorKind.Tester, ActorKind.Reviewer, ActorKind.Orchestrator, ActorKind.Owner })
            Assert.False(Eval(actor, PolicyAction.ReadHiddenTests, InA).IsAllowed);
    }

    [Theory]
    [InlineData(".aidw-hidden/OrdersHiddenTests.cs")]
    [InlineData("src/certs/signing.pfx")]
    [InlineData("config/secrets.prod.json")]
    [InlineData(".env")]
    public void Agents_cannot_read_protected_paths(string path) =>
        Assert.False(Eval(ActorKind.Coder, PolicyAction.ReadCode, InA with { Path = path }).IsAllowed);

    [Fact]
    public void Project_deny_patterns_apply_to_agents() =>
        Assert.False(Eval(ActorKind.Planner, PolicyAction.ReadCode, InA with { Path = "src/Legacy/Old.cs", ExtraDenyPatterns = ["src/Legacy/**"] }).IsAllowed);

    [Fact]
    public void Agents_have_no_side_effects()
    {
        foreach (var agent in new[] { ActorKind.Planner, ActorKind.Coder, ActorKind.Tester, ActorKind.Reviewer })
            foreach (var action in new[] { PolicyAction.WriteWorkspace, PolicyAction.RunSandbox, PolicyAction.GitCommit, PolicyAction.GitPush, PolicyAction.OpenPullRequest, PolicyAction.Approve })
                Assert.False(Eval(agent, action, InA).IsAllowed, $"{agent} must not {action}");
    }

    [Fact]
    public void Push_needs_pull_request_approval()
    {
        var ctx = InA with { Mode = TaskMode.Interactive, Gate = ApprovalGate.PullRequest };
        Assert.Equal(PolicyOutcome.RequireApproval, Eval(ActorKind.Orchestrator, PolicyAction.GitPush, ctx).Outcome);
        Assert.True(Eval(ActorKind.Orchestrator, PolicyAction.GitPush, ctx with { HasMatchingApproval = true }).IsAllowed);
    }

    [Fact]
    public void Nothing_is_pushed_in_benchmark_mode() =>
        Assert.False(Eval(ActorKind.Orchestrator, PolicyAction.GitPush,
            InA with { Mode = TaskMode.Benchmark, Gate = ApprovalGate.PullRequest, HasMatchingApproval = true }).IsAllowed);

    [Fact]
    public void Auto_approval_only_for_benchmark_fixtures()
    {
        Assert.True(Eval(ActorKind.System, PolicyAction.Approve, InA with { Mode = TaskMode.Benchmark, IsBenchmarkFixture = true }).IsAllowed);
        Assert.False(Eval(ActorKind.System, PolicyAction.Approve, InA with { Mode = TaskMode.Interactive }).IsAllowed);
        Assert.False(Eval(ActorKind.System, PolicyAction.Approve, InA with { Mode = TaskMode.Benchmark, IsBenchmarkFixture = false }).IsAllowed);
    }

    [Theory]
    [InlineData("**/Directory.Build.props", "Directory.Build.props", true)]
    [InlineData("**/Directory.Build.props", "src/App/Directory.Build.props", true)]
    [InlineData("**/*.pfx", "a/b/c.PFX", true)]
    [InlineData(".github/**", "src/.github2/x.yml", false)]
    [InlineData("src/*.cs", "src/a/b.cs", false)]
    public void Glob_matches_repository_paths(string pattern, string path, bool expected) =>
        Assert.Equal(expected, Glob.IsMatch(pattern, path));
}
