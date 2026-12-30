using System.Text.RegularExpressions;
using Aidw.Domain.Search;

namespace Aidw.Domain.Planning;

/// <summary>
/// A small model often lists files that have nothing to do with the request. When the request names a type that the
/// code declares, the plan is narrowed to the declaring files and new files, and it says what was left out.
/// </summary>
public static partial class PlanScope
{
    /// <summary>A name declared in more files than this does not point anywhere in particular.</summary>
    private const int MaxDeclaringFiles = 2;

    public static PlanDraft Narrow(PlanDraft plan, string request, IReadOnlyList<CodeChunk> chunks)
    {
        var names = Identifier().Matches(request).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var declared = chunks
            .Where(c => !c.FilePath.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)
                && !c.FilePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .SelectMany(c => Declaration().Matches(c.Content).Select(m => (Name: m.Groups["name"].Value, c.FilePath)))
            .Where(d => names.Contains(d.Name))
            .Distinct()
            .GroupBy(d => d.Name)
            .Where(g => g.Count() <= MaxDeclaringFiles)
            .SelectMany(g => g)
            .ToList();
        if (declared.Count == 0) return plan;

        var paths = declared.Select(d => d.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = chunks.Select(c => c.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = plan.Files
            .Where(f => paths.Contains(f.Path) || f.Change.Equals("Create", StringComparison.OrdinalIgnoreCase) && !existing.Contains(f.Path))
            .ToList();
        var left = plan.Files.Except(kept).Select(f => f.Path).ToList();
        kept.AddRange(declared
            .DistinctBy(d => d.FilePath)
            .Where(d => !kept.Any(f => f.Path.Equals(d.FilePath, StringComparison.OrdinalIgnoreCase)))
            .Select(d => new DraftFile(d.FilePath, "Modify", $"Declares {d.Name}, which the request names.")));

        var risks = left.Count == 0
            ? plan.Risks
            : [.. plan.Risks, $"Left out, because they do not declare what the request names: {string.Join(", ", left)}."];
        return plan with { Files = kept, Risks = risks };
    }

    [GeneratedRegex(@"\b[A-Z]\w{2,}\b")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[ \t]*(?:(?:export|default|public|internal|private|protected|static|sealed|abstract|partial|readonly)[ \t]+)*(?:class|record|interface|enum|struct)[ \t]+(?<name>\w+)", RegexOptions.Multiline)]
    private static partial Regex Declaration();
}
