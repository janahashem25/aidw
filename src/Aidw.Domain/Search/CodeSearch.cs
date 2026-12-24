namespace Aidw.Domain.Search;

/// <summary>A piece of one file at one snapshot, the unit that is indexed, searched and put in a context pack.</summary>
public sealed record CodeChunk(Guid Id, Guid ProjectId, Guid SnapshotId, string FilePath, int StartLine, int EndLine, string? Symbol, string Content);

public sealed record RankedChunk(Guid ChunkId, double Score);

/// <summary>Merges ranked result lists (full-text, vector) with Reciprocal Rank Fusion: score = sum of 1 / (60 + rank).</summary>
public static class RankFusion
{
    public const int K = 60;
    public const int TopPerSearch = 50;

    public static IReadOnlyList<RankedChunk> Merge(params IReadOnlyList<Guid>[] rankings)
    {
        var scores = new Dictionary<Guid, double>();
        foreach (var ranking in rankings)
        {
            var rank = 0;
            foreach (var id in ranking.Distinct().Take(TopPerSearch))
                scores[id] = scores.GetValueOrDefault(id) + 1.0 / (K + ++rank);
        }

        // The id breaks ties, so the same input always gives the same order.
        return scores.Select(s => new RankedChunk(s.Key, s.Value)).OrderByDescending(r => r.Score).ThenBy(r => r.ChunkId).ToList();
    }
}
