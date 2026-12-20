namespace JellyShare.Core;

/// <summary>
/// Which never-probed Remote titles to probe after a scan. A probe goes through the Play URL to an owner; when no
/// Copy's owner was reachable at the last Sync it can only fail, and would be queued again at every scan.
/// </summary>
public static class ProbePlan
{
    /// <summary>True when the title of this .strm has a Copy whose owner the last Sync read (or no Sync recorded any state).</summary>
    public static bool HasReachableCopy(string strmUrl, IReadOnlyDictionary<string, IReadOnlyList<Copy>> index, CircleState state)
    {
        if (KeyOf(strmUrl) is not { } key || !index.TryGetValue(key, out var copies))
        {
            return false;
        }

        // A version plays one Member's file only: it waits for that Member.
        if (ChoiceOf(strmUrl) is { } choice)
        {
            copies = copies.Where(c => string.Equals(c.Member, choice.Member, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return state.Members.Count == 0
               || copies.Any(c => state.Members.TryGetValue(c.Member, out var m) && m.Status == MemberStatus.Reachable);
    }

    /// <summary>The version a Play URL names (PlayLinks.Version), or null for a title's automatic Play URL.</summary>
    public static VersionChoice? ChoiceOf(string strmUrl)
    {
        var q = strmUrl.IndexOf('?', StringComparison.Ordinal);
        if (q < 0)
        {
            return null;
        }

        var query = strmUrl[(q + 1)..].Trim().Split('&')
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]), StringComparer.Ordinal);
        return query.TryGetValue("c", out var c) && query.TryGetValue("i", out var i) && query.TryGetValue("v", out var v)
            ? new VersionChoice(c, i, v)
            : null;
    }

    /// <summary>The Remote title key in a Play URL (…/JellyShare/Play/{key}[?…]), or null.</summary>
    public static string? KeyOf(string strmUrl)
    {
        var marker = "/" + CircleSync.PlayRoute + "/";
        var start = strmUrl.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var rest = strmUrl[(start + marker.Length)..].Trim();
        var end = rest.IndexOfAny(['?', '/']);
        var key = end < 0 ? rest : rest[..end];
        return key.Length > 0 ? key : null;
    }
}
