using Aidw.Domain.Patches;
using Aidw.Domain.Policy;
using Aidw.Domain.Search;

namespace Aidw.Domain.Coding;

/// <summary>The project's files as the Coder sees them: only what the code index holds, so no secret files.</summary>
public sealed class IndexedRepository : IRepositoryView
{
    private readonly Dictionary<string, string> _files;

    public IndexedRepository(IEnumerable<CodeChunk> chunks) =>
        _files = chunks.GroupBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join('\n', g.OrderBy(c => c.StartLine).Select(c => c.Content)), StringComparer.OrdinalIgnoreCase);

    public string? Content(string path) => _files.GetValueOrDefault(path);
    public bool Exists(string path) => _files.ContainsKey(path);
    public bool IsSymlink(string path) => false; // links are never indexed
    public bool IsInTestProject(string path) => IsTestPath(path);
    public bool IsExistingTestFile(string path) => Exists(path) && IsTestPath(path);

    private static bool IsTestPath(string path) =>
        path.Split('/')[..^1].Any(p => p.Equals("tests", StringComparison.OrdinalIgnoreCase) || p.EndsWith("Tests", StringComparison.OrdinalIgnoreCase));
}

public static class ChangeBuilder
{
    /// <summary>Why the Coder must not be asked about a planned file, or null when it may.</summary>
    public static string? SkipReason(string path, FileChange change, IndexedRepository repo)
    {
        var normal = PathRules.Normalize(path);
        if (normal is null) return "the path is not valid";
        if (DenyList.IsNeverReadable(normal) || DenyList.IsWriteDenied(normal) || DenyList.IsHiddenTestPath(normal)) return "agents may not change this file";
        if (change == FileChange.Delete) return "deleting files is left to you";
        if (normal.Split('/').Contains("Migrations", StringComparer.OrdinalIgnoreCase)) return "EF generates migrations; create it with dotnet ef";
        if (repo.IsExistingTestFile(normal)) return "existing tests may not be changed";
        if (change == FileChange.Modify && !repo.Exists(normal)) return "it is not in the indexed code";
        if (change == FileChange.Create && repo.Exists(normal)) return "it already exists";
        return change == FileChange.Create && !CodeFolder.IsIndexable(normal) ? "this kind of file is not supported" : null;
    }

    /// <summary>Turns one answer into a patch, or returns null and the reason.</summary>
    public static ProposedPatch? Build(
        string path, FileChange change, CodeAnswer? answer, IndexedRepository repo, out string problem, CodeRegion? focus = null)
    {
        if (answer is null) { problem = "the model did not give a usable answer"; return null; }

        var original = change == FileChange.Create ? null : repo.Content(path);
        string? changed;
        if (original is null)
        {
            changed = answer.Content;
            problem = "the model did not give the file's content";
        }
        else
        {
            // Never take a whole new file for an existing one: the model may have seen only part of it.
            if (answer.Edits.Count == 0) { problem = "the model did not say which lines to replace"; return null; }
            changed = TextPatch.Apply(focus?.Text ?? original, focus is null ? answer.Edits : WithoutRepeats(answer.Edits), out problem);
            problem = problem.TrimEnd('.');
            // Show what the model looked for, so a person can see why it failed.
            if (changed is null)
            {
                var wanted = answer.Edits.SelectMany(e => e.Find.Split('\n')).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 3) ?? "";
                if (wanted.Length > 0) problem += $" (it looked for \"{(wanted.Length > 80 ? wanted[..80] : wanted)}\")";
            }
            else if (focus is not null)
            {
                var lines = original.Split('\n').ToList();
                lines.RemoveRange(focus.Start, focus.Count);
                lines.InsertRange(focus.Start, changed.Split('\n'));
                changed = string.Join('\n', lines);
            }
        }
        if (changed is null) return null;

        if (TextPatch.Diff(path, original, changed) is not { } diff) { problem = "the answer changes nothing"; return null; }
        problem = "";
        return new ProposedPatch(path, diff);
    }

    /// <summary>
    /// A small model can add the same property after every line it looks at. Inside one type a repeated property
    /// never compiles, so an edit that only adds properties an earlier edit already added is dropped.
    /// </summary>
    private static List<CodeEdit> WithoutRepeats(IReadOnlyList<CodeEdit> edits)
    {
        var added = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<CodeEdit>();
        foreach (var edit in edits)
        {
            var before = edit.Find.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
            var lines = edit.Replace.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !before.Contains(l)).ToList();
            if (lines.Count > 0 && lines.All(l => l.Contains("{ get;", StringComparison.Ordinal) && added.Contains(l))) continue;
            added.UnionWith(lines);
            kept.Add(edit);
        }
        return kept;
    }
}
