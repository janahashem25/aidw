using Aidw.Domain.Evaluation;
using Aidw.Domain.Patches;
using Aidw.Domain.Planning;

namespace Aidw.Domain.Tests;

public class EvaluationTests
{
    private static PlanDraft Plan(params string[] files) =>
        new("s", ["step"], files.Select(f => new DraftFile(f, "Modify", "")).ToList(), [], "", "Low");

    [Fact]
    public void The_right_file_and_the_extra_files_are_counted() =>
        Assert.Equal(new PlanScore(true, true, 2), Scoring.Plan(Plan("a.cs", "b.cs", "c.cs"), "B.cs"));

    [Fact]
    public void No_plan_scores_nothing() => Assert.Equal(new PlanScore(false, false, 0), Scoring.Plan(null, "a.cs"));

    [Theory]
    [InlineData("--- a/x\n+++ b/x\n@@ -1 +1 @@\n-old\n+new Widget", true)]
    [InlineData("--- a/x\n+++ b/x\n@@ -1 +1 @@\n Widget\n-Widget\n+new", false)]
    public void Only_added_lines_are_searched(string diff, bool expected) =>
        Assert.Equal(expected, Scoring.Code(new ProposedPatch("x", diff), "", ["Widget"]).HasExpected);

    [Fact]
    public void A_property_added_twice_does_not_count()
    {
        var diff = "--- a/x\n+++ b/x\n@@ -1 +1,2 @@\n+int Size { get; }\n+int Size { get; }";
        Assert.False(Scoring.Code(new ProposedPatch("x", diff), "", ["Size"]).HasExpected);
    }

    [Fact]
    public void The_report_counts_results()
    {
        var result = new EvalResult(new EvalCase("id", "a | b", "x", []), new PlanScore(true, false, 1), new PlanScore(true, true, 0),
            new CodeScore(false, false, "no lines"), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));

        var report = Scoring.Markdown("m", new DateOnly(2026, 1, 2), [result], 8);

        Assert.Contains("1 of 8 tasks", report);
        Assert.Contains("| Model listed the right file | 0/1 |", report);
        Assert.Contains("a \\| b", report);
    }
}
