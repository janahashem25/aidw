using Aidw.Domain.Workflow;

namespace Aidw.Domain.Policy;

public interface IPolicyEngine
{
    PolicyDecision Evaluate(ActorKind actor, PolicyAction action, PolicyContext context);
}

/// <summary>
/// Default-deny policy engine. Rules follow the actor/permission table in the v2.0 specification.
/// Every decision names the rule that produced it, so the audit log can record it.
/// </summary>
public sealed class PolicyEngine : IPolicyEngine
{
    private static readonly ActorKind[] Agents = [ActorKind.Planner, ActorKind.Coder, ActorKind.Tester, ActorKind.Reviewer];

    public PolicyDecision Evaluate(ActorKind actor, PolicyAction action, PolicyContext context)
    {
        // Platform-level action: the only one that needs no project scope.
        if (action == PolicyAction.CreateProject)
            return actor == ActorKind.PlatformAdmin
                ? PolicyDecision.Allow("platform.create-project")
                : PolicyDecision.Deny("platform.create-project", "Only a platform Admin can create projects.");

        // Project isolation comes before every other rule: no scope, or a resource from another project, is denied.
        if (context.ScopeProjectId is not { IsEmpty: false } scope)
            return PolicyDecision.Deny("project.scope-required", "Project-level actions need a project scope.");
        if (context.ResourceProjectId is { } resource && resource != scope)
            return PolicyDecision.Deny("project.scope", $"Resource belongs to project {resource}, not {scope}.");

        if (action == PolicyAction.ReadCode && context.Path is { } p && context.ExtraDenyPatterns.Any(x => Glob.IsMatch(x, p))
            && actor is not (ActorKind.Owner or ActorKind.Viewer or ActorKind.PlatformAdmin))
            return PolicyDecision.Deny("project.deny-pattern", p);

        // Hidden benchmark tests: only the Evaluator, everyone else is denied, whatever else applies.
        if (action == PolicyAction.ReadHiddenTests)
            return actor == ActorKind.Evaluator
                ? PolicyDecision.Allow("hidden-tests.evaluator-only")
                : PolicyDecision.Deny("hidden-tests.evaluator-only");

        if (action == PolicyAction.ReadCode && context.Path is { } path)
        {
            if (DenyList.IsHiddenTestPath(path))
                return PolicyDecision.Deny("hidden-tests.path", path);
            if (Agents.Contains(actor) && DenyList.IsNeverReadable(path))
                return PolicyDecision.Deny("read.never-readable", path);
        }

        return (actor, action) switch
        {
            // People
            (ActorKind.Owner or ActorKind.Viewer, PolicyAction.ReadCode) => PolicyDecision.Allow("human.read"),
            (ActorKind.Owner, PolicyAction.ReadAudit) => PolicyDecision.Allow("owner.audit"),
            (ActorKind.Owner, PolicyAction.Approve) => PolicyDecision.Allow("owner.approve"),
            (ActorKind.Owner, PolicyAction.CancelTask) => PolicyDecision.Allow("owner.cancel"),
            (ActorKind.Owner, PolicyAction.RollbackTask) => PolicyDecision.Allow("owner.rollback"),
            (ActorKind.Owner, PolicyAction.ConfigureRepositories) => PolicyDecision.Allow("owner.repositories"),
            (ActorKind.Owner, PolicyAction.ConfigureProject) => PolicyDecision.Allow("owner.configure"),
            (ActorKind.Owner or ActorKind.PlatformAdmin, PolicyAction.ManageMembers) => PolicyDecision.Allow("members.manage"),
            (ActorKind.PlatformAdmin, PolicyAction.ReadAudit) => PolicyDecision.Allow("admin.audit"),
            (ActorKind.PlatformAdmin, PolicyAction.Approve) => PolicyDecision.Deny("admin.no-approve",
                "A platform Admin approves only as a project Owner."),

            // Benchmark auto-approval: only for benchmark tasks on fixture repositories.
            (ActorKind.System, PolicyAction.Approve) => context is { Mode: TaskMode.Benchmark, IsBenchmarkFixture: true }
                ? PolicyDecision.Allow("benchmark.auto-approve")
                : PolicyDecision.Deny("benchmark.auto-approve", "Automatic approval is only allowed for benchmark tasks on fixture repositories."),
            (ActorKind.System, PolicyAction.CancelTask) => PolicyDecision.Allow("system.expire"),

            // Agents: read-only tools plus their own proposal type. No side effects.
            (ActorKind.Planner or ActorKind.Coder or ActorKind.Tester or ActorKind.Reviewer, PolicyAction.ReadCode) => PolicyDecision.Allow("agent.read"),
            (ActorKind.Planner, PolicyAction.ProposePlan) => PolicyDecision.Allow("planner.plan"),
            (ActorKind.Coder, PolicyAction.ProposePatch) => PolicyDecision.Allow("coder.patch"),
            (ActorKind.Tester, PolicyAction.ProposeTests) => PolicyDecision.Allow("tester.tests"),
            (ActorKind.Reviewer, PolicyAction.ProposeReview) => PolicyDecision.Allow("reviewer.review"),

            // Orchestrator: all side effects, Git and GitHub writes only after the matching approval.
            (ActorKind.Orchestrator, PolicyAction.ReadCode) => PolicyDecision.Allow("orchestrator.read"),
            (ActorKind.Orchestrator, PolicyAction.CallModel) => PolicyDecision.Allow("orchestrator.model"),
            (ActorKind.Orchestrator, PolicyAction.RunSandbox) => PolicyDecision.Allow("orchestrator.sandbox"),
            (ActorKind.Orchestrator, PolicyAction.WriteWorkspace) => context.HasMatchingApproval
                ? PolicyDecision.Allow("orchestrator.write-approved")
                : PolicyDecision.NeedsApproval("orchestrator.write-approved", "Only approved patches may be applied."),
            (ActorKind.Orchestrator, PolicyAction.GitCommit) => context.HasMatchingApproval
                ? PolicyDecision.Allow("orchestrator.commit-approved")
                : PolicyDecision.NeedsApproval("orchestrator.commit-approved"),
            (ActorKind.Orchestrator, PolicyAction.GitPush or PolicyAction.OpenPullRequest) => GitHubWrite(context),

            // Evaluator: sandbox only.
            (ActorKind.Evaluator, PolicyAction.RunSandbox) => PolicyDecision.Allow("evaluator.sandbox"),
            (ActorKind.Evaluator, PolicyAction.ReadCode) => PolicyDecision.Allow("evaluator.read"),

            _ => PolicyDecision.Deny("default-deny", $"{actor} may not {action}."),
        };
    }

    private static PolicyDecision GitHubWrite(PolicyContext context)
    {
        if (context.Mode == TaskMode.Benchmark || context.IsBenchmarkFixture)
            return PolicyDecision.Deny("github.no-benchmark-writes", "Nothing is pushed to GitHub in benchmark mode.");
        if (context.Gate != ApprovalGate.PullRequest || !context.HasMatchingApproval)
            return PolicyDecision.NeedsApproval("github.pr-approval", "Push and PR need a pull-request approval for the current patch hash.");
        return PolicyDecision.Allow("github.pr-approval");
    }
}
