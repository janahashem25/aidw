using Aidw.Domain.Contracts;
using Aidw.Domain.Patches;
using Aidw.Domain.Planning;
using Aidw.Domain.Policy;
using Aidw.Domain.Search;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aidw.Infrastructure.Jobs;

/// <summary>The real Planner: finds code for the request in the project's folder, asks the model, and stores the plan for approval.</summary>
public sealed class PlanningHandler(
    AidwDbContext db, IModelGateway model, ArtifactService artifacts, IConfiguration config, ILogger<PlanningHandler> log) : IStepHandler
{
    /// <summary>Kept small so that a model without a GPU answers in minutes.</summary>
    private const int ContextTokens = 2_000;

    public TaskState State => TaskState.Planning;

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        var index = await ProjectCode.ReadAsync(db, config, log, task, ct);
        IReadOnlyList<CodeChunk> context = index is null
            ? []
            : ContextPackBuilder.Build(task.ProjectId.Value, index.SnapshotId, KeywordSearch.Rank(index.Chunks, task.Request), ContextTokens).Chunks;

        if (context.Count > 0)
            await artifacts.AddAsync(task, ArtifactKind.ContextPack,
                new { excerpts = context.Select(c => new { c.FilePath, c.StartLine, c.EndLine }).ToArray() }, ct);

        var answer = await model.CompleteAsync(task, ActorKind.Planner, PlannerPrompt.System,
            PlannerPrompt.User(task.Request, context, index is null ? null : PlannerPrompt.Mentions(task.Request, index.Chunks)), ct);
        var draft = PlannerPrompt.Parse(answer.Text)
            ?? throw new InvalidOperationException("The model did not return a usable plan.");

        var known = index?.Chunks.Select(c => c.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var risks = draft.Risks.ToList();
        risks.Add(context.Count == 0
            ? "Written without any code from the repository. Check every file name."
            : $"Written by a small local model from {context.Count} code excerpt(s). Check it before you approve.");

        var plan = new Plan
        {
            ProjectId = task.ProjectId, TaskId = task.Id, Attempt = task.Attempt, SnapshotSha = task.BaseSha ?? "",
            Summary = draft.Summary.Length > 0 ? draft.Summary : task.Title,
            Steps = draft.Steps.Select((s, i) => new PlanStep(i + 1, s)).ToList(),
            Files = draft.Files.Select(f =>
            {
                var change = Enum.TryParse<FileChange>(f.Change, ignoreCase: true, out var c) && Enum.IsDefined(c) ? c : FileChange.Modify;
                var missing = known is not null && change != FileChange.Create && !known.Contains(f.Path);
                return new PlanFileChange(f.Path, change, missing ? $"{f.Reason} (Not found in the code: check this path.)" : f.Reason);
            }).ToList(),
            Risks = risks,
            TestStrategy = draft.TestStrategy.Length > 0 ? draft.TestStrategy : "Not given by the model.",
            Complexity = Enum.TryParse<Complexity>(draft.Complexity, ignoreCase: true, out var x) && Enum.IsDefined(x) ? x : Complexity.Medium,
        };
        await artifacts.AddAsync(task, ArtifactKind.Plan, plan, ct);
        return new StepOutput(Trigger.PlanProduced);
    }
}
