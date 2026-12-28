using System.Text;

namespace Aidw.Domain.Coding;

/// <summary>Applies a model's edits to a copy of a file in memory, and writes the difference as a unified diff.</summary>
public static class TextPatch
{
    private const int Context = 3;
    private const long MaxComparisons = 4_000_000;

    /// <summary>
    /// Applies the edits in order. Each one must match exactly one place, first as written, then ignoring indentation.
    /// Returns null and the reason when one does not.
    /// </summary>
    public static string? Apply(string original, IReadOnlyList<CodeEdit> edits, out string problem)
    {
        var lines = Lines(original).ToList();
        foreach (var edit in edits)
        {
            var find = Trimmed(edit.Find);
            var replace = Trimmed(edit.Replace);
            if (find.Length == 0) { problem = "An edit named no lines to replace."; return null; }

            var places = Places(lines, find, (a, b) => a.TrimEnd() == b.TrimEnd());
            var reindent = false;
            if (places.Count == 0)
            {
                places = Places(lines, find, (a, b) => a.Trim() == b.Trim());
                reindent = true;
            }
            if (places.Count != 1)
            {
                problem = places.Count == 0
                    ? "The lines to replace are not in the file."
                    : "The lines to replace appear more than once in the file.";
                return null;
            }

            var at = places[0];
            if (reindent)
            {
                var from = Indent(find[0]);
                var to = Indent(lines[at]);
                replace = replace.Select(l => l.Length == 0 ? l : to + (l.StartsWith(from, StringComparison.Ordinal) ? l[from.Length..] : l.TrimStart())).ToArray();
            }
            lines.RemoveRange(at, find.Length);
            lines.InsertRange(at, replace);
        }
        problem = "";
        return string.Join('\n', lines);
    }

    /// <summary>A unified diff for one file, or null when nothing changes. A null original means a new file.</summary>
    public static string? Diff(string path, string? original, string changed)
    {
        var before = original is null ? [] : Lines(original);
        var after = Lines(changed);
        var operations = Compare(before, after);
        if (operations.All(o => o.Kind == ' ')) return null;

        var diff = new StringBuilder()
            .Append(original is null ? "--- /dev/null\n" : $"--- a/{path}\n")
            .Append($"+++ b/{path}\n");

        var i = 0;
        while (i < operations.Count)
        {
            if (operations[i].Kind == ' ') { i++; continue; }

            // A hunk runs from a few lines before this change until a long enough run of unchanged lines.
            var start = Math.Max(0, i - Context);
            var end = i;
            for (var j = i; j < operations.Count && j - end <= Context * 2; j++)
                if (operations[j].Kind != ' ') end = j;
            end = Math.Min(operations.Count - 1, end + Context);

            var hunk = operations.GetRange(start, end - start + 1);
            var oldCount = hunk.Count(o => o.Kind != '+');
            var newCount = hunk.Count(o => o.Kind != '-');
            var oldStart = operations.Take(start).Count(o => o.Kind != '+') + (oldCount == 0 ? 0 : 1);
            var newStart = operations.Take(start).Count(o => o.Kind != '-') + (newCount == 0 ? 0 : 1);
            diff.Append($"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@\n");
            foreach (var (kind, text) in hunk) diff.Append(kind).Append(text).Append('\n');
            i = end + 1;
        }
        return diff.ToString();
    }

    private static List<(char Kind, string Text)> Compare(string[] before, string[] after)
    {
        var head = 0;
        while (head < before.Length && head < after.Length && before[head] == after[head]) head++;
        var tail = 0;
        while (tail < before.Length - head && tail < after.Length - head && before[^(tail + 1)] == after[^(tail + 1)]) tail++;

        var a = before[head..(before.Length - tail)];
        var b = after[head..(after.Length - tail)];
        var result = before[..head].Select(l => (' ', l)).ToList();

        if ((long)a.Length * b.Length > MaxComparisons)
        {
            result.AddRange(a.Select(l => ('-', l)));
            result.AddRange(b.Select(l => ('+', l)));
        }
        else
        {
            // Longest common subsequence: length[i, j] is for a[i..] and b[j..].
            var length = new int[a.Length + 1, b.Length + 1];
            for (var i = a.Length - 1; i >= 0; i--)
                for (var j = b.Length - 1; j >= 0; j--)
                    length[i, j] = a[i] == b[j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);

            int x = 0, y = 0;
            while (x < a.Length || y < b.Length)
            {
                if (x < a.Length && y < b.Length && a[x] == b[y]) { result.Add((' ', a[x])); x++; y++; }
                else if (x < a.Length && (y == b.Length || length[x + 1, y] >= length[x, y + 1])) result.Add(('-', a[x++]));
                else result.Add(('+', b[y++]));
            }
        }

        result.AddRange(before[(before.Length - tail)..].Select(l => (' ', l)));
        return result;
    }

    private static List<int> Places(List<string> lines, string[] find, Func<string, string, bool> same)
    {
        var places = new List<int>();
        for (var i = 0; i + find.Length <= lines.Count; i++)
            if (Enumerable.Range(0, find.Length).All(k => same(lines[i + k], find[k]))) places.Add(i);
        return places;
    }

    private static string[] Lines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>The lines of an edit without blank lines around them.</summary>
    private static string[] Trimmed(string text) =>
        Lines(text).SkipWhile(string.IsNullOrWhiteSpace).Reverse().SkipWhile(string.IsNullOrWhiteSpace).Reverse().ToArray();

    private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];
}
