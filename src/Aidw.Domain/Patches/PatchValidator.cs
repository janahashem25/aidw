using Aidw.Domain.Policy;

namespace Aidw.Domain.Patches;

/// <summary>What the validator needs to know about the repository at the task's base commit.</summary>
public interface IRepositoryView
{
    bool Exists(string path);
    bool IsSymlink(string path);
    /// <summary>True when the path is inside a test project (a project that references xUnit, NUnit or MSTest).</summary>
    bool IsInTestProject(string path);
    /// <summary>True for an existing file that contains tests.</summary>
    bool IsExistingTestFile(string path);
}

public sealed record ProposedPatch(string Path, string UnifiedDiff);

public sealed record PlannedFile(string Path, FileChange Change);

public sealed record PatchViolation(string Path, string Rule, string Message);

public sealed record PatchValidationResult(IReadOnlyList<PatchViolation> Violations, int ChangedLines)
{
    public bool IsValid => Violations.Count == 0;
}

/// <summary>
/// Enforces the file-level rules of the v2.0 specification on Coder and Tester output,
/// before any patch is shown for approval or applied anywhere.
/// </summary>
public sealed class PatchValidator
{
    public const int MaxChangedLinesPerTask = 2000;
    public const long MaxAddedBytesPerFile = 300 * 1024;

    public PatchValidationResult Validate(
        ActorKind actor,
        IReadOnlyList<ProposedPatch> patches,
        IReadOnlyList<PlannedFile> planFiles,
        IReadOnlyList<string> plannedMigrations,
        IRepositoryView repo)
    {
        if (actor is not (ActorKind.Coder or ActorKind.Tester))
            throw new ArgumentException("Only Coder and Tester propose patches.", nameof(actor));

        var violations = new List<PatchViolation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalLines = 0;

        foreach (var patch in patches)
        {
            var path = PathRules.Normalize(patch.Path);
            if (path is null)
            {
                violations.Add(new(patch.Path, "path.invalid", "Path is absolute, escapes the repository, or contains invalid segments."));
                continue;
            }
            if (!seen.Add(path))
            {
                violations.Add(new(path, "path.duplicate", "The same file appears twice in one change set."));
                continue;
            }

            var diff = UnifiedDiff.Parse(patch.UnifiedDiff);
            if (diff is null)
            {
                violations.Add(new(path, "diff.malformed", "Not a valid single-file unified diff."));
                continue;
            }
            var diffPath = PathRules.Normalize(diff.NewPath ?? diff.OldPath ?? "");
            if (!string.Equals(diffPath, path, StringComparison.Ordinal))
            {
                violations.Add(new(path, "diff.path-mismatch", $"Diff headers name '{diffPath}', not '{path}'."));
                continue;
            }

            totalLines += diff.AddedLines + diff.RemovedLines;

            if (DenyList.IsWriteDenied(path) || DenyList.IsHiddenTestPath(path))
                violations.Add(new(path, "path.deny-list", "This file may not be changed by an agent."));

            if (repo.IsSymlink(path))
                violations.Add(new(path, "path.symlink", "Symbolic links may not be changed."));

            var exists = repo.Exists(path);
            if (diff.Change == FileChange.Create && exists)
                violations.Add(new(path, "diff.create-existing", "Diff creates a file that already exists."));
            if (diff.Change != FileChange.Create && !exists)
                violations.Add(new(path, "diff.missing-file", "Diff changes a file that does not exist."));

            if (diff.Change != FileChange.Create && repo.IsExistingTestFile(path))
                violations.Add(new(path, "tests.locked", "Existing tests may not be modified or deleted."));

            if (diff.AddedBytes > MaxAddedBytesPerFile)
                violations.Add(new(path, "size.file", $"More than {MaxAddedBytesPerFile / 1024} KB added to one file."));

            if (actor == ActorKind.Coder && !IsPlanned(path, diff.Change, planFiles, plannedMigrations))
                violations.Add(new(path, "plan.scope", "File is not in the approved plan."));

            if (actor == ActorKind.Tester)
            {
                if (diff.Change != FileChange.Create)
                    violations.Add(new(path, "tester.create-only", "The Tester may only create new files."));
                if (!repo.IsInTestProject(path))
                    violations.Add(new(path, "tester.test-project", "The Tester may only write inside test projects."));
            }
        }

        if (totalLines > MaxChangedLinesPerTask)
            violations.Add(new("*", "size.task", $"More than {MaxChangedLinesPerTask} changed lines in one task."));

        return new PatchValidationResult(violations, totalLines);
    }

    private static bool IsPlanned(string path, FileChange change, IReadOnlyList<PlannedFile> planFiles, IReadOnlyList<string> migrations)
    {
        if (planFiles.Any(f => string.Equals(PathRules.Normalize(f.Path), path, StringComparison.OrdinalIgnoreCase) && f.Change == change))
            return true;

        // EF Core migration files are generated with a timestamp prefix, so match the planned migration name instead of the exact path.
        if (change == FileChange.Create && path.Contains("/Migrations/", StringComparison.OrdinalIgnoreCase))
        {
            var file = Path.GetFileNameWithoutExtension(path);
            if (file.EndsWith(".Designer", StringComparison.OrdinalIgnoreCase)) file = file[..^".Designer".Length];
            return migrations.Any(m => file.EndsWith("_" + m, StringComparison.OrdinalIgnoreCase));
        }

        // The model snapshot changes whenever a planned migration is added.
        return migrations.Count > 0 && change == FileChange.Modify && path.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase);
    }
}

public static class PathRules
{
    /// <summary>Returns a repository-relative path with '/' separators, or null when the path is unsafe.</summary>
    public static string? Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 400) return null;
        if (path.Any(c => c == '\0' || char.IsControl(c))) return null;
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || (p.Length > 1 && p[1] == ':') || p.StartsWith("~", StringComparison.Ordinal)) return null;
        var parts = p.Split('/');
        if (parts.Any(s => s is "" or "." or "..")) return null;
        return string.Join('/', parts);
    }
}
