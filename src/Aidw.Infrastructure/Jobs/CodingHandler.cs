using System.Text.Json;
using Aidw.Domain.Coding;
using Aidw.Domain.Contracts;
using Aidw.Domain.Patches;
using Aidw.Domain.Policy;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aidw.Infrastructure.Jobs;

/// <summary>
/// The Coder: asks the model for the changes of each file in the approved plan and stores them as diffs
/// for approval. It only reads the project folder; nothing is written, built or run.
/// </summary>
public sealed class CodingHandler(
    AidwDbContext db, IModelGateway model, ArtifactService artifacts, PatchValidator validator,
    IConfiguration config, ILogger<CodingHandler> log) : IStepHandler
{
    /// <summary>Each file is one model call, which takes minutes without a GPU.</summary>
    private const int MaxFiles = 3;

    public TaskState State => TaskState.Coding;

    private sealed record ApprovedPlan(string Summary, IReadOnlyList<PlanStep> Steps, IReadOnlyList<PlanFileChange> Files);

    private sealed record PreviousChanges(IReadOnlyList<ProposedPatch> Patches, string? Notes);

    public async Task<StepOutput> RunAsync(DevTask task, CancellationToken ct)
    {
        var json = await db.Artifacts.AsNoTracking()
            .Where(a => a.TaskId == task.Id && a.Kind == ArtifactKind.Plan)
            .OrderByDescending(a => a.CreatedAt).Select(a => a.ContentJson).FirstAsync(ct);
        var plan = JsonSerializer.Deserialize<ApprovedPlan>(json, AidwDbContext.JsonOptions)
            ?? throw new InvalidOperationException("The approved plan could not be read.");

        var index = await ProjectCode.ReadAsync(db, config, log, task, ct)
            ?? throw new InvalidOperationException("The Coder needs the project's code folder (Search:Folders).");
        var repo = new IndexedRepository(index.Chunks);

        // On another attempt, pass on why the last one produced nothing.
        string? previousProblem = null;
        if (task.Attempt > 1)
        {
            var last = await db.Artifacts.AsNoTracking()
                .Where(a => a.TaskId == task.Id && a.Kind == ArtifactKind.ChangeSet)
                .OrderByDescending(a => a.CreatedAt).Select(a => a.ContentJson).FirstOrDefaultAsync(ct);
            var changes = last is null ? null : JsonSerializer.Deserialize<PreviousChanges>(last, AidwDbContext.JsonOptions);
            if (changes is { Patches.Count: 0 }) previousProblem = changes.Notes;
        }

        var patches = new List<ProposedPatch>();
        var skipped = new List<string>();
        var asked = 0;
        foreach (var file in plan.Files)
        {
            var path = PathRules.Normalize(file.Path) ?? file.Path;
            var reason = ChangeBuilder.SkipReason(path, file.Change, repo)
                ?? (asked == MaxFiles ? $"only {MaxFiles} files are changed in one attempt" : null);
            if (reason is not null)
            {
                skipped.Add($"{path}: {reason}.");
                continue;
            }

            asked++;
            var content = file.Change == FileChange.Create ? null : repo.Content(path);
            // Show only the class the request names, when there is one.
            var focus = content is null ? null : CoderPrompt.Focus(content, task.Request);
            var answer = await model.CompleteAsync(task, ActorKind.Coder, CoderPrompt.System,
                CoderPrompt.User(task.Request, plan.Summary, plan.Steps.Select(s => s.Description).ToList(), path, file.Reason, focus?.Text ?? content, previousProblem), ct);

            if (ChangeBuilder.Build(path, file.Change, CoderPrompt.Parse(answer.Text), repo, out var problem, focus) is { } patch)
                patches.Add(patch);
            else
                skipped.Add($"{path}: {problem}.");
        }

        var check = validator.Validate(ActorKind.Coder, patches,
            plan.Files.Select(f => new PlannedFile(f.Path, f.Change)).ToList(), [], repo);
        if (!check.IsValid)
            return new StepOutput(Trigger.PolicyViolation, string.Join(" ", check.Violations.Select(v => $"{v.Path}: {v.Message}")));

        var notes = patches.Count == 0
            ? "No change could be proposed."
            : "Proposed by a small local model. Nothing was applied, built or tested: read it before you approve.";
        if (skipped.Count > 0) notes += " Left out: " + string.Join(" ", skipped);

        await artifacts.AddAsync(task, ArtifactKind.ChangeSet, new ChangeSet
        {
            ProjectId = task.ProjectId, TaskId = task.Id, Attempt = task.Attempt, SnapshotSha = task.BaseSha ?? "",
            Patches = patches, Notes = notes,
        }, ct);

        // With nothing to review the task stops here; the notes above say why.
        return patches.Count == 0 ? new StepOutput(Trigger.StepFailed, notes) : new StepOutput(Trigger.PatchesValid);
    }
}
