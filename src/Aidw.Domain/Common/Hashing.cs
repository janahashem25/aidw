using System.Security.Cryptography;
using System.Text;

namespace Aidw.Domain.Common;

public static class Hashing
{
    /// <summary>Lower-case hex SHA-256 of the UTF-8 text.</summary>
    public static string Sha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Hash of a change set: patches sorted by path, so the order an agent listed them in does not matter.</summary>
    public static string PatchSetHash(IEnumerable<(string Path, string Diff)> patches)
    {
        var sb = new StringBuilder();
        foreach (var (path, diff) in patches.OrderBy(p => p.Path, StringComparer.Ordinal))
            sb.Append(path).Append('\n').Append(diff.Replace("\r\n", "\n")).Append("\n\0\n");
        return Sha256(sb.ToString());
    }
}

/// <summary>Tamper-evident hash chain for the append-only audit log.</summary>
public static class AuditChain
{
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>Each project has its own chain; platform events (sign-in, project creation) use the platform chain.</summary>
    public static string ChainKey(Projects.ProjectId? projectId) => projectId is { } p ? p.ToString() : "platform";

    public static string ComputeHash(string previousHash, string chainKey, long seq, DateTimeOffset at, string actorType, string? actorId,
        string action, string? target, string? decision, string? rule, string? detail)
    {
        var payload = string.Join('\u001f',
            previousHash, chainKey, seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
            at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            actorType, actorId ?? "", action, target ?? "", decision ?? "", rule ?? "", detail ?? "");
        return Hashing.Sha256(payload);
    }
}

public static class IdempotencyKeys
{
    public static string Step(Projects.ProjectId projectId, Guid taskId, Workflow.TaskState state, int attempt, int replans) =>
        $"{projectId.Value:N}:{taskId:N}:{state}:{attempt}:{replans}";
}
