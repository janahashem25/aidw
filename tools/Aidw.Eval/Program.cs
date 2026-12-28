using System.Diagnostics;
using System.Text.Json;
using Aidw.Domain.Coding;
using Aidw.Domain.Evaluation;
using Aidw.Domain.Patches;
using Aidw.Domain.Planning;
using Aidw.Domain.Policy;
using Aidw.Domain.Search;
using Aidw.Domain.Workflow;
using Aidw.Infrastructure.Ai;
using Microsoft.Extensions.AI;

// Runs the fixed tasks in cases.json through the Planner and the Coder with the local model, and writes
// docs/evaluation.md. Run it from the repository root. No database is used and no source file is changed.
//   dotnet run --project tools/Aidw.Eval               all tasks
//   dotnet run --project tools/Aidw.Eval -- <task id>  one task, printed only

var root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "Aidw.slnx")))
{
    Console.Error.WriteLine("Run this from the folder that contains Aidw.slnx.");
    return 1;
}

var model = Environment.GetEnvironmentVariable("AIDW_EVAL_MODEL") ?? "qwen2.5-coder:3b";
var cases = JsonSerializer.Deserialize<List<EvalCase>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cases.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
var only = args.FirstOrDefault();
var selected = cases.Where(c => only is null || c.Id == only).ToList();
if (selected.Count == 0)
{
    Console.Error.WriteLine($"No such task. Tasks: {string.Join(", ", cases.Select(c => c.Id))}");
    return 1;
}

var projectId = Guid.NewGuid();
var index = CodeFolder.Read(root, projectId);
// The model must not see the tasks and their answers.
var chunks = index.Chunks
    .Where(c => !c.FilePath.StartsWith("tools/", StringComparison.Ordinal) && c.FilePath != "docs/evaluation.md")
    .ToList();
var repo = new IndexedRepository(chunks);
// Checked before the slow part: a task whose file is not indexed cannot be measured.
if (selected.FirstOrDefault(c => !repo.Exists(c.File)) is { } unreadable)
{
    Console.Error.WriteLine($"Task {unreadable.Id}: {unreadable.File} is not in the code index.");
    return 1;
}
using var client = new OllamaChatClient(new Uri("http://127.0.0.1:11434"), model);
var results = new List<EvalResult>();

foreach (var task in selected)
{
    Console.WriteLine($"[{results.Count + 1}/{selected.Count}] {task.Request}");
    var context = ContextPackBuilder.Build(projectId, index.SnapshotId, KeywordSearch.Rank(chunks, task.Request), PlannerPrompt.ContextTokens).Chunks;

    var watch = Stopwatch.StartNew();
    var planAnswer = await Ask(PlannerPrompt.System, PlannerPrompt.User(task.Request, context, PlannerPrompt.Mentions(task.Request, chunks)));
    if (planAnswer is null) return 1;
    var planTime = watch.Elapsed;
    var plan = PlannerPrompt.Parse(planAnswer);
    var planScore = Scoring.Plan(plan, task.File);
    var narrowed = Scoring.Plan(plan is null ? null : PlanScope.Narrow(plan, task.Request, chunks), task.File);

    var content = repo.Content(task.File)!;
    var focus = CoderPrompt.Focus(content, task.Request);
    var reason = plan?.Files.FirstOrDefault(f => f.Path.Equals(task.File, StringComparison.OrdinalIgnoreCase))?.Reason ?? "";

    watch.Restart();
    var codeAnswer = await Ask(CoderPrompt.System, CoderPrompt.User(
        task.Request, plan?.Summary ?? task.Request, plan?.Steps ?? [], task.File, reason, focus?.Text ?? content));
    if (codeAnswer is null) return 1;
    var codeTime = watch.Elapsed;

    var patch = ChangeBuilder.Build(task.File, FileChange.Modify, CoderPrompt.Parse(codeAnswer), repo, out var problem, focus);
    if (patch is not null)
    {
        var check = new PatchValidator().Validate(ActorKind.Coder, [patch], [new PlannedFile(task.File, FileChange.Modify)], [], repo);
        if (!check.IsValid) (patch, problem) = (null, check.Violations[0].Message);
    }
    var codeScore = Scoring.Code(patch, problem, task.Expect);

    results.Add(new EvalResult(task, planScore, narrowed, codeScore, planTime, codeTime));
    Console.WriteLine($"    right file: {planScore.FoundFile} -> {narrowed.FoundFile}, other files: {planScore.OtherFiles} -> {narrowed.OtherFiles}, diff: {codeScore.Diff}, expected text: {codeScore.HasExpected}. {codeScore.Problem}");
    if (only is not null && patch is not null) Console.WriteLine(patch.UnifiedDiff);

    // Written after every task, so that stopping early keeps what was measured.
    if (only is null)
        File.WriteAllText(Path.Combine(root, "docs", "evaluation.md"),
            Scoring.Markdown(model, DateOnly.FromDateTime(DateTime.UtcNow), results, selected.Count));
}

Console.WriteLine(only is null ? "Report: docs/evaluation.md" : "Done.");
return 0;

async Task<string?> Ask(string system, string user)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
    try
    {
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user)],
            new ChatOptions { ResponseFormat = ChatResponseFormat.Json }, timeout.Token);
        return response.Text;
    }
    catch (Exception e) when (e is HttpRequestException or InvalidOperationException or OperationCanceledException)
    {
        Console.Error.WriteLine($"The model could not be reached. Is Ollama running? {e.Message}");
        return null;
    }
}
