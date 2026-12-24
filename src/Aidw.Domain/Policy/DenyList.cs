namespace Aidw.Domain.Policy;

/// <summary>Paths no agent may change, and paths no agent may read. From "File-level rules" in the v2.0 specification.</summary>
public static class DenyList
{
    /// <summary>Patterns no patch may touch. Build configuration is included because it runs during every build.</summary>
    public static readonly IReadOnlyList<string> WritePatterns =
    [
        ".git/**",
        ".github/**",
        "**/*.pfx",
        "**/*.key",
        "**/*.pem",
        "**/*.snk",
        "**/secrets*.json",
        "**/Directory.Build.props",
        "**/Directory.Build.targets",
        "**/Directory.Packages.props",
        "**/NuGet.config",
        "**/nuget.config",
        "**/global.json",
    ];

    /// <summary>Patterns agents may never read.</summary>
    public static readonly IReadOnlyList<string> ReadPatterns =
    [
        ".git/**",
        "**/*.pfx",
        "**/*.key",
        "**/*.pem",
        "**/*.snk",
        "**/secrets*.json",
        "**/.env",
        "**/.env.*",
    ];

    /// <summary>Hidden benchmark tests are mounted only in evaluation containers, under this root.</summary>
    public const string HiddenTestRoot = ".aidw-hidden/";

    public static bool IsWriteDenied(string normalizedPath) => WritePatterns.Any(p => Glob.IsMatch(p, normalizedPath));

    public static bool IsNeverReadable(string normalizedPath) => ReadPatterns.Any(p => Glob.IsMatch(p, normalizedPath));

    public static bool IsHiddenTestPath(string path) =>
        path.Replace('\\', '/').TrimStart('/').StartsWith(HiddenTestRoot, StringComparison.OrdinalIgnoreCase);
}
