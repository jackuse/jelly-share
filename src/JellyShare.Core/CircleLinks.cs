namespace JellyShare.Core;

/// <summary>Where this Home server stands with one friend: joining takes one step on each side, in any order.</summary>
/// <param name="Friend">The Member's name; for a friend who is not a Member yet, the end of their account's name.</param>
/// <param name="Shared">Their Circle account exists here: they can read our Catalog.</param>
/// <param name="Connected">They are a Member: we read their Catalog.</param>
public sealed record CircleLink(string Friend, bool Shared, bool Connected);

/// <summary>
/// Works out the links from what the Home server already holds, its Members and its users, so nothing more is stored
/// and accounts made before this existed count too. An account renamed by hand is no longer recognised.
/// </summary>
public static class CircleLinks
{
    private const string Prefix = "circle-";

    /// <summary>The Members in their order, then the friends with an account here who are not Members yet, by name.</summary>
    public static IReadOnlyList<CircleLink> Of(IEnumerable<string> members, IEnumerable<string> userNames)
    {
        var accounts = userNames
            .Where(u => u.Length > Prefix.Length && u.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var links = members.Select(m => new CircleLink(m, accounts.Contains(CircleAccount.UserName(m)), Connected: true)).ToList();

        accounts.ExceptWith(links.Select(l => CircleAccount.UserName(l.Friend)));
        links.AddRange(accounts
            .Select(a => new CircleLink(a[Prefix.Length..], Shared: true, Connected: false))
            .OrderBy(l => l.Friend, StringComparer.OrdinalIgnoreCase));
        return links;
    }
}
