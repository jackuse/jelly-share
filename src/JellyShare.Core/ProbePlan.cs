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

        return state.Members.Count == 0
               || copies.Any(c => state.Members.TryGetValue(c.Member, out var m) && m.Status == MemberStatus.Reachable);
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
