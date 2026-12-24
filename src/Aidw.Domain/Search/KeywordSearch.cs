using System.Text.RegularExpressions;

namespace Aidw.Domain.Search;

/// <summary>
/// Keyword search without a database or a model: one ranking by content (BM25), one by file path and symbol,
/// merged with <see cref="RankFusion"/>. It finds words, not meaning.
/// </summary>
public static partial class KeywordSearch
{
    private const double K1 = 1.2, B = 0.75;

    public static IReadOnlyList<CodeChunk> Rank(IReadOnlyList<CodeChunk> chunks, string query, int take = 10)
    {
        var terms = Words(query).Distinct().ToList();
        if (terms.Count == 0 || chunks.Count == 0) return [];

        var docs = chunks.Select(c => Words(c.Content).GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count())).ToList();
        var lengths = docs.Select(d => (double)d.Values.Sum()).ToList();
        var average = Math.Max(1, lengths.Average());
        var idf = terms.ToDictionary(t => t, t =>
        {
            var n = docs.Count(d => d.ContainsKey(t));
            return Math.Log(1 + (chunks.Count - n + 0.5) / (n + 0.5));
        });

        var byContent = Ordered(chunks, i => terms.Sum(t =>
        {
            var f = docs[i].GetValueOrDefault(t);
            return f == 0 ? 0 : idf[t] * f * (K1 + 1) / (f + K1 * (1 - B + B * lengths[i] / average));
        }));
        var byName = Ordered(chunks, i =>
        {
            var name = Words(chunks[i].FilePath + " " + chunks[i].Symbol).ToHashSet();
            return terms.Count(name.Contains);
        });

        var byId = chunks.ToDictionary(c => c.Id);
        return RankFusion.Merge(byContent, byName).Take(take).Select(r => byId[r.ChunkId]).ToList();
    }

    private static List<Guid> Ordered(IReadOnlyList<CodeChunk> chunks, Func<int, double> score) =>
        Enumerable.Range(0, chunks.Count)
            .Select(i => (chunks[i], Score: score(i)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Item1.FilePath, StringComparer.Ordinal).ThenBy(x => x.Item1.StartLine)
            .Select(x => x.Item1.Id)
            .ToList();

    /// <summary>Lower-case words; "OrderDiscount" also gives "order" and "discount".</summary>
    public static IEnumerable<string> Words(string text)
    {
        foreach (Match word in Word().Matches(text))
        {
            var parts = Part().Matches(word.Value);
            if (word.Value.Length > 1) yield return word.Value.ToLowerInvariant();
            if (parts.Count > 1)
                foreach (Match part in parts)
                    if (part.Value.Length > 1) yield return part.Value.ToLowerInvariant();
        }
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{Nd}+")]
    private static partial Regex Part();
}
