namespace Aidw.Domain.Search;

public enum SymbolEdgeKind { Calls, Registers, Tests }

public sealed record SymbolEdge(string From, string To, SymbolEdgeKind Kind);

public static class SymbolGraph
{
    public const int SeedCount = 10;

    /// <summary>
    /// Symbols one hop from the first <see cref="SeedCount"/> seeds: callers, callees, DI registrations and related tests.
    /// The seeds themselves are not repeated.
    /// </summary>
    public static IReadOnlyList<string> Expand(IReadOnlyList<string> rankedSymbols, IReadOnlyList<SymbolEdge> edges)
    {
        var seeds = rankedSymbols.Distinct(StringComparer.Ordinal).Take(SeedCount).ToList();
        var seen = new HashSet<string>(seeds, StringComparer.Ordinal);
        var found = new List<string>();

        foreach (var seed in seeds)
        foreach (var edge in edges)
        {
            var other = edge.From == seed ? edge.To : edge.To == seed ? edge.From : null;
            if (other is not null && seen.Add(other)) found.Add(other);
        }

        return found;
    }
}
