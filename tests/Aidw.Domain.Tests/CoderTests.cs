using Aidw.Domain.Coding;
using Aidw.Domain.Patches;
using Aidw.Domain.Policy;
using Aidw.Domain.Search;
using Xunit;

namespace Aidw.Domain.Tests;

public class CoderTests
{
    private const string File = "public class Comment\n{\n    public int Id { get; set; }\n    public string Text { get; set; }\n}";

    private static IndexedRepository Repo(params (string Path, string Content)[] files) =>
        new(files.Select(f => new CodeChunk(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), f.Path, 1, f.Content.Split('\n').Length, null, f.Content)));

    [Fact]
    public void Edit_becomes_a_diff_that_the_validator_accepts()
    {
        var repo = Repo(("src/Comment.cs", File));
        var answer = CoderPrompt.Parse("""{"edits":[{"find":"    public int Id { get; set; }","replace":"    public int Id { get; set; }\n    public string Author { get; set; }"}]}""");

        var patch = ChangeBuilder.Build("src/Comment.cs", FileChange.Modify, answer, repo, out _);

        Assert.NotNull(patch);
        Assert.Contains("+    public string Author { get; set; }", patch.UnifiedDiff);
        var summary = UnifiedDiff.Parse(patch.UnifiedDiff)!;
        Assert.Equal((1, 0), (summary.AddedLines, summary.RemovedLines));
        var result = new PatchValidator().Validate(ActorKind.Coder, [patch], [new("src/Comment.cs", FileChange.Modify)], [], repo);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void Wrong_indentation_is_matched_and_corrected()
    {
        var changed = TextPatch.Apply(File, [new("public string Text { get; set; }", "public string Body { get; set; }")], out _);

        Assert.Contains("\n    public string Body { get; set; }\n", changed);
    }

    [Theory]
    [InlineData("public int Missing;")]
    [InlineData("{ get; set; }")]
    public void Lines_that_are_missing_are_refused(string find) =>
        Assert.Null(TextPatch.Apply(File, [new(find, "x")], out _));

    [Fact]
    public void Lines_found_twice_are_refused()
    {
        Assert.Null(TextPatch.Apply("a\nb\na", [new("a", "c")], out var problem));
        Assert.Contains("more than once", problem);
    }

    [Fact]
    public void A_new_file_is_a_diff_from_nothing()
    {
        var patch = ChangeBuilder.Build("src/New.cs", FileChange.Create, new([], "public class New { }\n"), Repo(), out _);

        Assert.Equal(FileChange.Create, UnifiedDiff.Parse(patch!.UnifiedDiff)!.Change);
    }

    [Fact]
    public void A_whole_file_is_not_accepted_for_an_existing_one() =>
        Assert.Null(ChangeBuilder.Build("src/Comment.cs", FileChange.Modify, new([], "gone"), Repo(("src/Comment.cs", File)), out _));

    [Fact]
    public void Far_apart_changes_give_two_hunks()
    {
        var before = string.Join('\n', Enumerable.Range(1, 40).Select(i => $"line {i}"));
        var after = before.Replace("line 3\n", "line three\n").Replace("line 30\n", "line thirty\n");

        var summary = UnifiedDiff.Parse(TextPatch.Diff("a.cs", before, after)!)!;

        Assert.Equal((2, 2, 2), (summary.Hunks, summary.AddedLines, summary.RemovedLines));
    }

    [Theory]
    [InlineData(".env", FileChange.Modify)]
    [InlineData("../outside.cs", FileChange.Create)]
    [InlineData("tests/App.Tests/CommentTests.cs", FileChange.Modify)]
    [InlineData("src/Missing.cs", FileChange.Modify)]
    [InlineData("src/Comment.cs", FileChange.Delete)]
    public void Files_the_coder_must_not_touch_are_skipped(string path, FileChange change) =>
        Assert.NotNull(ChangeBuilder.SkipReason(path, change,
            Repo(("src/Comment.cs", File), ("tests/App.Tests/CommentTests.cs", "x"))));

    private const string TwoClasses =
        "public class Project\n{\n    public string Name { get; set; }\n}\n\npublic class ProjectMember\n{\n    public string Name { get; set; }\n}";

    [Fact]
    public void The_named_class_is_shown_alone_and_edited_in_place()
    {
        var focus = CoderPrompt.Focus(TwoClasses, "Add a Description property to the Project class")!;
        Assert.DoesNotContain("ProjectMember", focus.Text);

        // This line is in both classes, but only once in the named one.
        var answer = new CodeAnswer([new("    public string Name { get; set; }", "    public string Name { get; set; }\n    public string Description { get; set; }")], null);
        var patch = ChangeBuilder.Build("src/E.cs", FileChange.Modify, answer, Repo(("src/E.cs", TwoClasses)), out _, focus);

        Assert.Contains("@@ -1,6 +1,7 @@", patch!.UnifiedDiff);
    }

    [Fact]
    public void A_property_repeated_by_the_model_is_added_once()
    {
        const string code = "public class Project\n{\n    public int Id { get; set; }\n    public string Name { get; set; }\n}";
        const string extra = "\n    public string Description { get; set; }";
        var answer = new CodeAnswer(
        [
            new("    public int Id { get; set; }", "    public int Id { get; set; }" + extra),
            new("    public string Name { get; set; }", "    public string Name { get; set; }" + extra),
        ], null);

        var patch = ChangeBuilder.Build("src/E.cs", FileChange.Modify, answer, Repo(("src/E.cs", code)), out _,
            CoderPrompt.Focus(code, "Add a Description property to the Project class"));

        Assert.Single(patch!.UnifiedDiff.Split('\n').Where(l => l.StartsWith('+') && l.Contains("Description")));
    }

    [Fact]
    public void No_class_is_picked_when_the_request_names_none() =>
        Assert.Null(CoderPrompt.Focus(TwoClasses, "Add a priority to comments"));

    [Fact]
    public void Migrations_are_not_edited() =>
        Assert.NotNull(ChangeBuilder.SkipReason("src/Data/Migrations/Snapshot.cs", FileChange.Modify, Repo(("src/Data/Migrations/Snapshot.cs", "x"))));

    [Fact]
    public void Long_files_are_shortened_around_the_request()
    {
        var content = string.Join('\n', Enumerable.Range(1, 900).Select(i => i == 700 ? "public void Approve() { }" : $"// filler line number {i}"));

        var excerpt = CoderPrompt.Excerpt(content, "approve");

        Assert.Contains("public void Approve()", excerpt);
        Assert.True(excerpt.Length <= CoderPrompt.MaxFileCharacters + 500);
    }
}
