using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aidw.Domain.Policy;

namespace Aidw.Domain.Search;

public sealed record FolderIndex(Guid SnapshotId, IReadOnlyList<CodeChunk> Chunks, int Files, bool Truncated);

/// <summary>
/// Reads the source files of one local folder into chunks. Secret files are never read into the index,
/// secret-looking values are masked, and links are never followed, so nothing outside the folder is reached.
/// </summary>
public static partial class CodeFolder
{
    public const int ChunkLines = 60;
    public const int MaxFileBytes = 200_000;
    public const int MaxFiles = 3_000;
    public const long MaxTotalBytes = 20_000_000;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".vs", ".idea", "bin", "obj", "node_modules", "dist", "packages", "TestResults" };

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".slnx", ".sln", ".razor", ".cshtml", ".ts", ".tsx", ".js", ".jsx",
        ".css", ".html", ".sql", ".py", ".php", ".json", ".xml", ".yml", ".yaml", ".md",
    };

    public static FolderIndex Read(string folder, Guid projectId)
    {
        var root = new DirectoryInfo(folder);
        if (!root.Exists) throw new DirectoryNotFoundException("The code folder does not exist.");
        if (IsLink(root)) throw new InvalidOperationException("The code folder must not be a link.");

        var files = new List<(string Path, string[] Lines)>();
        var truncated = false;
        long total = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };

        while (pending.Count > 0 && !truncated)
        {
            foreach (var entry in pending.Pop().EnumerateFileSystemInfos("*", options).OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (IsLink(entry)) continue;
                if (entry is DirectoryInfo dir)
                {
                    if (!SkippedFolders.Contains(dir.Name)) pending.Push(dir);
                    continue;
                }

                var file = (FileInfo)entry;
                var relative = System.IO.Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
                if (!IsIndexable(relative) || file.Length > MaxFileBytes) continue;
                if (files.Count >= MaxFiles || total + file.Length > MaxTotalBytes) { truncated = true; break; }

                var lines = File.ReadAllLines(file.FullName);
                if (lines.Length == 0 || lines.Any(l => l.Contains('\0') || l.Contains("PRIVATE KEY-----", StringComparison.Ordinal))) continue;
                total += file.Length;
                files.Add((relative, lines.Select(Mask).ToArray()));
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

        // The snapshot id is a hash of what was indexed: the same content gives the same id.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, lines) in files)
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\0" + string.Join('\n', lines) + "\0"));
        var snapshotId = new Guid(hash.GetHashAndReset().AsSpan(0, 16));

        var chunks = new List<CodeChunk>();
        foreach (var (path, lines) in files)
            for (var start = 0; start < lines.Length; start += ChunkLines)
            {
                var part = lines.Skip(start).Take(ChunkLines).ToArray();
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{projectId}\0{path}\0{start}")).AsSpan(0, 16));
                chunks.Add(new CodeChunk(id, projectId, snapshotId, path, start + 1, start + part.Length, SymbolIn(part), string.Join('\n', part)));
            }

        return new FolderIndex(snapshotId, chunks, files.Count, truncated);
    }

    /// <summary>
    /// The folder configured for one project (Search:Folders:{project key}), or null with the reason.
    /// Two projects must never read the same files, so overlapping folders are refused.
    /// </summary>
    public static string? ForProject(IEnumerable<KeyValuePair<string, string?>> configured, string key, out string problem)
    {
        var folders = configured.Where(f => !string.IsNullOrWhiteSpace(f.Value))
            .ToDictionary(f => f.Key, f => f.Value!, StringComparer.OrdinalIgnoreCase);

        if (!folders.TryGetValue(key, out var folder) || !System.IO.Path.IsPathFullyQualified(folder))
        {
            problem = $"Search is not set up for this project. Set Search:Folders:{key} to the full path of its code.";
            return null;
        }
        if (folders.Any(f => !f.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && Overlaps(folder, f.Value)))
        {
            problem = "This project's code folder overlaps another project's folder. Each project needs its own.";
            return null;
        }
        problem = "";
        return folder;
    }

    public static bool IsIndexable(string relativePath)
    {
        var name = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        return !DenyList.IsNeverReadable(relativePath)
            && !name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("secret", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("credential", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase)
            && Extensions.Contains(System.IO.Path.GetExtension(name));
    }

    /// <summary>Replaces secret-looking values. It is a safety net, not a secret scanner.</summary>
    public static string Mask(string line)
    {
        line = KnownToken().Replace(line, "***");
        line = ConnectionPassword().Replace(line, "${key}=***");
        return NamedSecret().Replace(line, "${start}***${quote}");
    }

    /// <summary>True when one folder is the other or is inside it.</summary>
    public static bool Overlaps(string a, string b)
    {
        static string Full(string p) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(p)).Replace('\\', '/') + "/";
        string x = Full(a), y = Full(b);
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLink(FileSystemInfo info) => info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info is DirectoryInfo;

    private static string? SymbolIn(string[] lines)
    {
        foreach (var line in lines)
        {
            var match = Declaration().Match(line);
            if (match.Success) return match.Groups["name"].Value;
        }
        return null;
    }

    [GeneratedRegex(@"^\s*(?:export\s+|default\s+|public\s+|internal\s+|private\s+|protected\s+|static\s+|sealed\s+|abstract\s+|partial\s+|async\s+|readonly\s+)*(?:class|record|interface|enum|struct|function|def)\s+(?<name>\w+)")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}")]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"\b(?<key>password|pwd)\s*=\s*[^;""'\s)]{3,}", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionPassword();

    [GeneratedRegex(@"(?<start>(?:password|passwd|secret|token|api[_\-]?key|connectionstring)\w*[""']?\s*(?:=|:)\s*[$@]?(?<quote>[""']))[^""']{4,}\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex NamedSecret();
}
