namespace Aidw.Domain.Search;

public sealed record ContextPack(Guid ProjectId, Guid SnapshotId, IReadOnlyList<CodeChunk> Chunks, int Tokens, int TokenBudget);

/// <summary>Fills a context pack with chunks in rank order, up to a token budget.</summary>
public static class ContextPackBuilder
{
    public const int DefaultTokenBudget = 40_000;

    /// <summary>A rough estimate: about four characters per token.</summary>
    public static int EstimateTokens(string text) => (text.Length + 3) / 4;

    public static ContextPack Build(Guid projectId, Guid snapshotId, IEnumerable<CodeChunk> ranked, int tokenBudget = DefaultTokenBudget)
    {
        var chosen = new List<CodeChunk>();
        var seen = new HashSet<Guid>();
        var tokens = 0;

        foreach (var chunk in ranked)
        {
            // Queries already filter by project and snapshot. This stops a mistake there from reaching a prompt.
            if (chunk.ProjectId != projectId || chunk.SnapshotId != snapshotId)
                throw new InvalidOperationException($"Chunk {chunk.Id} belongs to another project or snapshot.");

            if (!seen.Add(chunk.Id)) continue;
            var size = EstimateTokens(chunk.Content);
            if (tokens + size > tokenBudget) continue; // a smaller, lower-ranked chunk may still fit

            chosen.Add(chunk);
            tokens += size;
        }

        return new ContextPack(projectId, snapshotId, chosen, tokens, tokenBudget);
    }
}
