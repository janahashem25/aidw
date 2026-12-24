using Aidw.Domain.Planning;

namespace Aidw.Domain.Tests;

public class PlannerPromptTests
{
    [Fact]
    public void Reads_a_plan_wrapped_in_other_text()
    {
        var draft = PlannerPrompt.Parse("""
            Here it is:
            {"summary":"Add discount","steps":["Add property",{"description":"Test it"}],
             "files":[{"path":"src\\Order.cs","change":"Modify","reason":"new field"}],"risks":["data"],"testStrategy":"unit","complexity":"Low"}
            """);

        Assert.NotNull(draft);
        Assert.Equal(2, draft!.Steps.Count);
        Assert.Equal("src/Order.cs", Assert.Single(draft.Files).Path);
    }

    [Fact]
    public void Mentions_show_what_already_exists()
    {
        var chunk = new Aidw.Domain.Search.CodeChunk(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "src/Entities.cs", 10, 12, null,
            "public sealed class Approval\n{\n    public string? Comment { get; set; }");

        var lines = PlannerPrompt.Mentions("Add a comment field to approvals", [chunk]);

        Assert.Contains("src/Entities.cs:12: public string? Comment { get; set; }", lines);
    }

    [Fact]
    public void Repeated_steps_are_listed_once() =>
        Assert.Single(PlannerPrompt.Parse("""{"steps":["Do it","do it"]}""")!.Steps);

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"summary\": \"x\" }")]
    [InlineData("{ \"steps\": [ ")]
    public void Refuses_an_answer_that_is_not_a_plan(string answer) => Assert.Null(PlannerPrompt.Parse(answer));

    [Theory]
    [InlineData("../other-project/Secret.cs")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData(".env")]
    public void Drops_paths_outside_the_repository_or_secret(string path)
    {
        var draft = PlannerPrompt.Parse($$"""{"steps":["a"],"files":[{"path":"{{path}}"}]}""");

        Assert.Empty(draft!.Files);
    }
}
