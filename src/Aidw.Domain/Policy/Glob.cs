namespace Aidw.Domain.Policy;

/// <summary>
/// Minimal glob matcher for repository-relative paths with '/' separators.
/// Supports '**' (any number of segments, including none), '*' (within one segment) and '?'. Case-insensitive.
/// </summary>
public static class Glob
{
    public static bool IsMatch(string pattern, string path)
    {
        var p = pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var s = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return MatchSegments(p, 0, s, 0);
    }

    private static bool MatchSegments(string[] p, int pi, string[] s, int si)
    {
        while (pi < p.Length)
        {
            if (p[pi] == "**")
            {
                if (pi == p.Length - 1) return true;
                for (var k = si; k <= s.Length; k++)
                    if (MatchSegments(p, pi + 1, s, k)) return true;
                return false;
            }
            if (si >= s.Length || !MatchSegment(p[pi], s[si])) return false;
            pi++;
            si++;
        }
        return si == s.Length;
    }

    private static bool MatchSegment(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t])))
            {
                p++; t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++; mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1; t = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
