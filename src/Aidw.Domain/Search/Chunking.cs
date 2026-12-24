namespace Aidw.Domain.Search;

public sealed record LineRange(int Start, int End);

public static class Chunking
{
    public const int MaxLines = 400;

    /// <summary>Splits a symbol or file (1-based, inclusive lines) into ranges of at most <see cref="MaxLines"/> lines.</summary>
    public static IReadOnlyList<LineRange> Split(int startLine, int endLine)
    {
        if (startLine < 1 || endLine < startLine)
            throw new ArgumentOutOfRangeException(nameof(endLine), $"Invalid line range {startLine}-{endLine}.");

        var ranges = new List<LineRange>();
        for (var start = startLine; start <= endLine; start += MaxLines)
            ranges.Add(new LineRange(start, Math.Min(start + MaxLines - 1, endLine)));
        return ranges;
    }
}
