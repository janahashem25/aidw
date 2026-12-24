using Aidw.Domain.Search;

namespace Aidw.Domain.Tests;

public sealed class CodeFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("aidw-search-").FullName;
    private static readonly Guid Project = Guid.NewGuid();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void Search_finds_the_file_that_declares_the_word()
    {
        Write("src/OrderDiscount.cs", "public sealed class OrderDiscount\n{\n    public decimal Amount { get; set; }\n}");
        Write("src/User.cs", "public sealed class User\n{\n}");

        var index = CodeFolder.Read(_root, Project);
        var hits = KeywordSearch.Rank(index.Chunks, "discount");

        Assert.Equal("src/OrderDiscount.cs", Assert.Single(hits).FilePath);
        Assert.Equal("OrderDiscount", hits[0].Symbol);
    }

    [Fact]
    public void Secret_files_and_build_output_are_not_indexed()
    {
        Write(".env", "KEY=planted");
        Write("appsettings.json", "{ \"x\": \"planted\" }");
        Write("secrets.json", "{ \"x\": \"planted\" }");
        Write("bin/Out.cs", "// planted");
        Write("key.pem", "planted");
        Write("A.cs", "// kept");

        var index = CodeFolder.Read(_root, Project);

        Assert.Equal("A.cs", Assert.Single(index.Chunks).FilePath);
    }

    [Theory]
    [InlineData("var password = \"hunter2hunter2\";")]
    [InlineData("\"ApiKey\": \"hunter2hunter2\"")]
    [InlineData("Host=db;Username=app;Password=hunter2hunter2;")]
    [InlineData("var x = \"sk-hunter2hunter2hunter2\";")]
    public void Planted_secrets_are_masked(string line)
    {
        Assert.DoesNotContain("hunter2", CodeFolder.Mask(line));
    }

    [Fact]
    public void Long_files_are_split_and_chunks_carry_the_project()
    {
        Write("Long.cs", string.Join('\n', Enumerable.Range(1, 130).Select(i => $"// line {i}")));

        var index = CodeFolder.Read(_root, Project);

        Assert.Equal(3, index.Chunks.Count);
        Assert.Equal(121, index.Chunks[2].StartLine);
        Assert.Equal(130, index.Chunks[2].EndLine);
        Assert.All(index.Chunks, c => Assert.Equal(Project, c.ProjectId));
    }

    [Fact]
    public void Folders_of_two_projects_may_not_overlap()
    {
        var a = Path.Combine(_root, "shop");

        Assert.True(CodeFolder.Overlaps(a, _root));
        Assert.True(CodeFolder.Overlaps(a, a + Path.DirectorySeparatorChar));
        Assert.False(CodeFolder.Overlaps(a, a + "-admin"));
    }
}
