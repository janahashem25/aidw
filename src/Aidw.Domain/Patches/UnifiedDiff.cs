namespace Aidw.Domain.Patches;

public enum FileChange
{
    Modify,
    Create,
    Delete,
}

/// <summary>What a single-file unified diff claims to do, read from its headers and hunks.</summary>
public sealed record DiffSummary(
    string? OldPath,
    string? NewPath,
    FileChange Change,
    int AddedLines,
    int RemovedLines,
    long AddedBytes,
    int Hunks);

public static class UnifiedDiff
{
    /// <summary>Parses a unified diff for exactly one file. Returns null when it is malformed or covers several files.</summary>
    public static DiffSummary? Parse(string diff)
    {
        if (string.IsNullOrWhiteSpace(diff)) return null;

        string? oldPath = null, newPath = null;
        bool sawOld = false, sawNew = false, inHunk = false, lastWasTripleMinus = false;
        int added = 0, removed = 0, hunks = 0;
        long addedBytes = 0;

        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            if (!inHunk && line.StartsWith("--- ", StringComparison.Ordinal))
            {
                if (sawOld) return null; // a second file
                sawOld = true;
                oldPath = StripPrefix(line[4..]);
                continue;
            }
            if (!inHunk && line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                if (!sawOld || sawNew) return null;
                sawNew = true;
                newPath = StripPrefix(line[4..]);
                continue;
            }
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                if (!sawNew) return null;
                inHunk = true;
                hunks++;
                continue;
            }
            if (!inHunk) continue; // "diff --git", "index", "new file mode" lines
            // Inside a hunk, "--- x" followed by "+++ y" is a second file header: one patch must cover one file.
            if (line.StartsWith("+++ ", StringComparison.Ordinal) && lastWasTripleMinus) return null;
            lastWasTripleMinus = line.StartsWith("--- ", StringComparison.Ordinal);
            if (line.Length == 0) continue;
            switch (line[0])
            {
                case '+': added++; addedBytes += line.Length - 1; break;
                case '-': removed++; break;
                case ' ': case '\\': break;
                default: return null;
            }
        }

        if (!sawOld || !sawNew || hunks == 0) return null;

        var change = oldPath is null ? FileChange.Create : newPath is null ? FileChange.Delete : FileChange.Modify;
        if (change == FileChange.Modify && !string.Equals(oldPath, newPath, StringComparison.Ordinal)) return null; // renames are not allowed
        return new DiffSummary(oldPath, newPath, change, added, removed, addedBytes, hunks);
    }

    private static string? StripPrefix(string header)
    {
        var path = header.Split('\t')[0].Trim();
        if (path == "/dev/null") return null;
        if (path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal)) path = path[2..];
        return path;
    }
}
