using Aidw.Domain.Search;

namespace Aidw.Domain.Tests;

public class SearchTests
{
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Snapshot = Guid.NewGuid();

    private static CodeChunk Chunk(int length, Guid? project = null) =>
        new(Guid.NewGuid(), project ?? Project, Snapshot, "src/A.cs", 1, 10, null, new string('x', length));

    [Fact]
    public void Fusion_ranks_a_result_found_by_both_searches_first()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();

        var merged = RankFusion.Merge([a, b], [c, b]);

        Assert.Equal(b, merged[0].ChunkId);
        Assert.Equal(2.0 / 62, merged[0].Score, 10);
        Assert.Equal(3, merged.Count);
    }

    [Fact]
    public void Fusion_uses_only_the_top_50_of_each_search()
    {
        var ids = Enumerable.Range(0, 80).Select(_ => Guid.NewGuid()).ToList();

        Assert.Equal(50, RankFusion.Merge(ids).Count);
    }

    [Fact]
    public void Expansion_goes_one_hop_in_both_directions()
    {
        SymbolEdge[] edges =
        [
            new("Controller", "Service", SymbolEdgeKind.Calls),
            new("Service", "Repository", SymbolEdgeKind.Calls),
            new("Repository", "Database", SymbolEdgeKind.Calls),
            new("ServiceTests", "Service", SymbolEdgeKind.Tests),
        ];

        var found = SymbolGraph.Expand(["Service"], edges);

        Assert.Equal(new[] { "Controller", "Repository", "ServiceTests" }, found.ToArray());
    }

    [Fact]
    public void Pack_stays_within_the_budget_and_keeps_rank_order()
    {
        CodeChunk first = Chunk(40), tooBig = Chunk(400), small = Chunk(20);

        var pack = ContextPackBuilder.Build(Project, Snapshot, [first, tooBig, small, first], tokenBudget: 20);

        Assert.Equal(new[] { first, small }, pack.Chunks.ToArray());
        Assert.Equal(15, pack.Tokens);
    }

    [Fact]
    public void Pack_refuses_a_chunk_from_another_project()
    {
        var other = Chunk(40, Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => ContextPackBuilder.Build(Project, Snapshot, [other]));
    }

    [Theory]
    [InlineData(1, 400, 1)]
    [InlineData(1, 401, 2)]
    [InlineData(10, 1000, 3)]
    public void Chunks_are_at_most_400_lines(int start, int end, int expected)
    {
        var ranges = Chunking.Split(start, end);

        Assert.Equal(expected, ranges.Count);
        Assert.All(ranges, r => Assert.True(r.End - r.Start + 1 <= Chunking.MaxLines));
        Assert.Equal(start, ranges[0].Start);
        Assert.Equal(end, ranges[^1].End);
    }
}
