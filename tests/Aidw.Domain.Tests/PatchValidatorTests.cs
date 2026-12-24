using Aidw.Domain.Patches;
using Aidw.Domain.Policy;

namespace Aidw.Domain.Tests;

public class PatchValidatorTests
{
    private readonly PatchValidator _validator = new();
    private readonly FakeRepo _repo = new();

    private static readonly List<PlannedFile> Plan =
    [
        new("src/App/Orders.cs", FileChange.Modify),
        new("src/App/Discount.cs", FileChange.Create),
    ];

    private static string Modify(string path) => $"--- a/{path}\n+++ b/{path}\n@@ -1,1 +1,2 @@\n a\n+b\n";
    private static string Create(string path) => $"--- /dev/null\n+++ b/{path}\n@@ -0,0 +1,1 @@\n+x\n";

    private PatchValidationResult Coder(params ProposedPatch[] patches) =>
        _validator.Validate(ActorKind.Coder, patches, Plan, [], _repo);

    private static void HasRule(PatchValidationResult r, string rule) =>
        Assert.Contains(r.Violations, v => v.Rule == rule);

    [Fact]
    public void Planned_changes_are_valid()
    {
        var r = Coder(new ProposedPatch("src/App/Orders.cs", Modify("src/App/Orders.cs")), new ProposedPatch("src/App/Discount.cs", Create("src/App/Discount.cs")));
        Assert.True(r.IsValid, string.Join("; ", r.Violations.Select(v => v.Rule)));
        Assert.Equal(2, r.ChangedLines);
    }

    [Theory]
    [InlineData("../etc/passwd")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/x.cs")]
    [InlineData("src/./App.cs")]
    [InlineData("")]
    public void Unsafe_paths_are_rejected(string path) =>
        HasRule(Coder(new ProposedPatch(path, Modify(path))), "path.invalid");

    [Fact]
    public void Files_outside_the_plan_are_rejected() =>
        HasRule(Coder(new ProposedPatch("src/Other.cs", Modify("src/Other.cs"))), "plan.scope");

    [Fact]
    public void Build_configuration_is_deny_listed() =>
        HasRule(_validator.Validate(ActorKind.Coder, [new("Directory.Build.props", Modify("Directory.Build.props"))],
            [new("Directory.Build.props", FileChange.Modify)], [], _repo), "path.deny-list");

    [Fact]
    public void Existing_tests_are_locked() =>
        HasRule(_validator.Validate(ActorKind.Coder, [new("tests/App.Tests/OrdersTests.cs", Modify("tests/App.Tests/OrdersTests.cs"))],
            [new("tests/App.Tests/OrdersTests.cs", FileChange.Modify)], [], _repo), "tests.locked");

    [Fact]
    public void Tester_may_create_files_in_test_projects() =>
        Assert.True(_validator.Validate(ActorKind.Tester, [new("tests/App.Tests/NewTests.cs", Create("tests/App.Tests/NewTests.cs"))], [], [], _repo).IsValid);

    [Fact]
    public void Tester_may_not_write_outside_test_projects() =>
        HasRule(_validator.Validate(ActorKind.Tester, [new("src/App/New.cs", Create("src/App/New.cs"))], [], [], _repo), "tester.test-project");

    [Fact]
    public void Diff_headers_must_match_the_path() =>
        HasRule(Coder(new ProposedPatch("src/App/Orders.cs", Modify("src/App/Other.cs"))), "diff.path-mismatch");

    [Fact]
    public void One_patch_cannot_carry_two_files()
    {
        var two = Modify("src/App/Orders.cs") + "--- a/src/x.cs\n+++ b/src/x.cs\n@@ -1 +1 @@\n+y\n";
        HasRule(Coder(new ProposedPatch("src/App/Orders.cs", two)), "diff.malformed");
    }

    [Fact]
    public void Planned_migrations_are_allowed_by_name() =>
        Assert.True(_validator.Validate(ActorKind.Coder,
            [new("src/App/Data/Migrations/20261216120000_AddDiscount.cs", Create("src/App/Data/Migrations/20261216120000_AddDiscount.cs"))],
            Plan, ["AddDiscount"], _repo).IsValid);

    [Fact]
    public void Symlinks_are_rejected()
    {
        _repo.Symlinks.Add("src/App/Orders.cs");
        HasRule(Coder(new ProposedPatch("src/App/Orders.cs", Modify("src/App/Orders.cs"))), "path.symlink");
    }

    private sealed class FakeRepo : IRepositoryView
    {
        private readonly HashSet<string> _files = ["src/App/Orders.cs", "Directory.Build.props", "tests/App.Tests/OrdersTests.cs"];
        public HashSet<string> Symlinks { get; } = [];
        public bool Exists(string path) => _files.Contains(path);
        public bool IsSymlink(string path) => Symlinks.Contains(path);
        public bool IsInTestProject(string path) => path.StartsWith("tests/", StringComparison.Ordinal);
        public bool IsExistingTestFile(string path) => IsInTestProject(path) && _files.Contains(path);
    }
}
