using Aidw.Domain.Planning;
using Aidw.Domain.Search;

namespace Aidw.Domain.Tests;

public class PlanScopeTests
{
    private static CodeChunk Chunk(string path, string content) =>
        new(Guid.NewGuid(), Guid.Empty, Guid.Empty, path, 1, 1, null, content);

    private static readonly CodeChunk[] Code =
    [
        Chunk("src/Shop.cs", "namespace S;\n\npublic sealed class Widget\n{\n}\npublic class WidgetBox { }"),
        Chunk("src/Other.cs", "public class Gadget\n{\n    // uses the Widget class\n}"),
    ];

    private static PlanDraft Plan(params (string Path, string Change)[] files) =>
        new("s", ["step"], files.Select(f => new DraftFile(f.Path, f.Change, "")).ToList(), [], "", "Low");

    [Fact]
    public void Only_the_declaring_file_and_new_files_are_kept_and_the_rest_is_named()
    {
        var plan = PlanScope.Narrow(Plan(("src/Other.cs", "Modify"), ("src/New.cs", "Create")), "Add a colour to the Widget class", Code);

        Assert.Equal(["src/New.cs", "src/Shop.cs"], plan.Files.Select(f => f.Path));
        Assert.Contains("src/Other.cs", Assert.Single(plan.Risks));
    }

    [Fact]
    public void A_request_that_names_no_declared_type_changes_nothing()
    {
        var plan = Plan(("src/Other.cs", "Modify"));
        Assert.Equal(plan, PlanScope.Narrow(plan, "Make the page faster", Code));
    }
}
