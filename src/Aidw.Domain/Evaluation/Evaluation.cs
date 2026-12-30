using System.Globalization;
using System.Text;
using Aidw.Domain.Patches;
using Aidw.Domain.Planning;

namespace Aidw.Domain.Evaluation;

/// <summary>One fixed task: the file that has to change, and text the new lines should contain.</summary>
public sealed record EvalCase(string Id, string Request, string File, IReadOnlyList<string> Expect);

public sealed record PlanScore(bool Usable, bool FoundFile, int OtherFiles);

public sealed record CodeScore(bool Diff, bool HasExpected, string Problem);

/// <summary><c>Plan</c> is the model's own list of files; <c>Narrowed</c> is the same list after <see cref="PlanScope"/>.</summary>
public sealed record EvalResult(EvalCase Case, PlanScore Plan, PlanScore Narrowed, CodeScore Code, TimeSpan PlanTime, TimeSpan CodeTime);

/// <summary>
/// Scores what the Planner and the Coder returned. The checks are simple on purpose: they show whether the right
/// file was found and whether the expected text was added, not whether the code is correct.
/// </summary>
public static class Scoring
{
    public static PlanScore Plan(PlanDraft? plan, string file)
    {
        if (plan is null) return new(false, false, 0);
        var found = plan.Files.Count(f => f.Path.Equals(file, StringComparison.OrdinalIgnoreCase));
        return new(true, found > 0, plan.Files.Count - found);
    }

    public static CodeScore Code(ProposedPatch? patch, string problem, IReadOnlyList<string> expect)
    {
        if (patch is null) return new(false, false, problem);
        var added = string.Join('\n', patch.UnifiedDiff.Split('\n')
            .Where(l => l.StartsWith('+') && !l.StartsWith("+++", StringComparison.Ordinal))
            .Select(l => l[1..]));
        var missing = expect.Where(e => !added.Contains(e, StringComparison.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0) return new(true, false, $"the new lines do not contain {string.Join(", ", missing)}");

        // The same property added twice does not compile, so it does not count.
        var repeated = added.Split('\n').Select(l => l.Trim())
            .Where(l => l.Contains("{ get;", StringComparison.Ordinal))
            .GroupBy(l => l, StringComparer.Ordinal).Any(g => g.Count() > 1);
        return new(true, !repeated, repeated ? "the same property is added more than once" : "");
    }

    public static string Markdown(string model, DateOnly date, IReadOnlyList<EvalResult> results, int total)
    {
        var done = results.Count;
        var text = new StringBuilder()
            .Append("# Evaluation of the Planner and the Coder\n\n")
            .Append($"Model `{model}`, {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, {done} of {total} tasks.\n\n")
            .Append("| Measure | Result |\n|---|---|\n")
            .Append($"| Planner returned a usable plan | {results.Count(r => r.Plan.Usable)}/{done} |\n")
            .Append($"| Model listed the right file | {results.Count(r => r.Plan.FoundFile)}/{done} |\n")
            .Append($"| Right file after the plan was narrowed | {results.Count(r => r.Narrowed.FoundFile)}/{done} |\n")
            .Append($"| Other files listed by the model, all tasks | {results.Sum(r => r.Plan.OtherFiles)} |\n")
            .Append($"| Other files after narrowing, all tasks | {results.Sum(r => r.Narrowed.OtherFiles)} |\n")
            .Append($"| Coder produced a valid diff | {results.Count(r => r.Code.Diff)}/{done} |\n")
            .Append($"| Diff contains the expected text | {results.Count(r => r.Code.HasExpected)}/{done} |\n\n")
            .Append("The Coder is given the right file even when the Planner missed it, so the two are measured separately. ")
            .Append("\"Contains the expected text\" does not mean the code is correct: nothing is built or run.\n\n")
            .Append("Narrowing keeps only the files that declare a type named in the request, and new files. Both numbers come from the ")
            .Append("same model answers. The rule was written after reading earlier results of these tasks, and most of them name a ")
            .Append("type, so they favour it.\n\n")
            .Append("| Task | Right file | Other files | Narrowed: right file | Narrowed: other files | Diff | Expected text | Plan (s) | Code (s) | Problem |\n")
            .Append("|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var r in results)
            text.Append($"| {Cell(r.Case.Request)} | {Yes(r.Plan.FoundFile)} | {r.Plan.OtherFiles} | {Yes(r.Narrowed.FoundFile)} | {r.Narrowed.OtherFiles} | {Yes(r.Code.Diff)} | {Yes(r.Code.HasExpected)} ")
                .Append($"| {r.PlanTime.TotalSeconds:0} | {r.CodeTime.TotalSeconds:0} | {Cell(r.Code.Problem)} |\n");
        return text.ToString();
    }

    private static string Yes(bool value) => value ? "yes" : "no";

    private static string Cell(string text) => text.Replace("|", "\\|").Replace('\n', ' ').Replace('\r', ' ');
}
