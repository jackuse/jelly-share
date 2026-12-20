using System.Globalization;
using System.Text;

namespace JellyShare.Core;

/// <summary>
/// Decides which Remote titles a Home server should show, given its own titles and the other Members' Catalogs.
/// Rules (docs/design.md): one entry per title; the Member's own Copy hides the Remote title;
/// series are merged per episode; titles without TMDB/IMDB/TVDB identity are skipped.
/// </summary>
public static partial class CirclePlanner
{
    public const string MoviesFolder = "movies";
    public const string ShowsFolder = "shows";

    public static IReadOnlyList<RemoteTitle> Plan(IEnumerable<Title> ownTitles, IEnumerable<MemberCatalog> catalogs)
    {
        var owned = new HashSet<string>(ownTitles.SelectMany(TitleKeys.All), StringComparer.Ordinal);

        // Deterministic: Members sorted by name, so names and Copy order don't depend on fetch order.
        var entries = catalogs
            .OrderBy(c => c.Member, StringComparer.Ordinal)
            .SelectMany(c => c.Entries.Select(e => (c.Member, e.ItemId, e.Title, e.Sources, Keys: TitleKeys.All(e.Title))))
            .Where(e => e.Keys.Count > 0)
            .ToList();

        // Two Copies are the same title when they share any id, directly or through a third Copy
        // (TMDB only + TMDB/IMDB + IMDB only). Union-find over the keys.
        var titles = new KeyGroups();
        foreach (var e in entries)
        {
            titles.Join(e.Keys);
        }

        string Find(string k) => titles.Find(k);

        var ownedRoots = owned.Select(Find).ToHashSet(StringComparer.Ordinal);
        var result = new List<RemoteTitle>();
        var series = SeriesFolders(entries.Where(e => e.Title.Kind == TitleKind.Episode).Select(e => e.Title));
        var groups = entries
            .Where(e => !ownedRoots.Contains(Find(e.Keys[0])))
            .GroupBy(e => Find(e.Keys[0]), StringComparer.Ordinal)
            .Select(g =>
            {
                // The group's key is its most preferred id (TMDB before IMDB, TVDB before TMDB);
                // the first Copy carrying that id names the title.
                var best = g.OrderBy(e => Rank(e.Keys[0])).ThenBy(e => e.Keys[0], StringComparer.Ordinal).First();
                var copies = g.Select(e => new Copy(e.Member, e.ItemId)).Distinct().ToList();
                var files = g.DistinctBy(e => (e.Member, e.ItemId))
                    .SelectMany(e => (e.Sources is { Count: > 0 } s ? s : [new SourceFile(e.ItemId, null)]).Select(f => (Copy: new Copy(e.Member, e.ItemId), File: f)))
                    .ToList();
                return (Key: best.Keys[0], best.Title, Copies: copies, Files: files);
            })
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var (key, title, copies, files) in groups)
        {
            var path = title.Kind == TitleKind.Movie ? MoviePath(title) : EpisodePath(title, series);
            result.Add(new RemoteTitle(key, title.Kind, path, copies, Versions(path, files)));
        }

        return result;
    }

    /// <summary>
    /// The versions offered next to the automatic .strm, one per file in the Circle, when there are several: Copies in
    /// index order, then the owner's files in their order. Jellyfin groups "Name - label.strm" with "Name.strm".
    /// </summary>
    private static List<TitleVersion> Versions(string mainPath, IReadOnlyList<(Copy Copy, SourceFile File)> files)
    {
        if (files.Count < 2)
        {
            return [];
        }

        var stem = mainPath[..^".strm".Length];
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var versions = new List<TitleVersion>();
        foreach (var (copy, file) in files)
        {
            var label = Safe(Quality(file.Width) is { } q ? $"{copy.Member} {q}" : copy.Member);
            var unique = label;
            for (var n = 2; !used.Add(unique); n++)
            {
                unique = string.Create(CultureInfo.InvariantCulture, $"{label} {n}");
            }

            versions.Add(new TitleVersion(copy, file.Id, unique, $"{stem} - {unique}.strm"));
        }

        return versions;
    }

    /// <summary>
    /// A quality word for a video width. Never "1080p" and the like: Jellyfin 12.4 makes an episode version whose name
    /// holds one the main version, a new item, and the episode's watch state is lost (docs/spikes/04-strm-versions.md).
    /// </summary>
    public static string? Quality(int? width) => width switch
    {
        null or <= 0 => null,
        >= 3200 => "4K",
        >= 1700 => "Full HD",
        >= 1100 => "HD",
        _ => "SD",
    };

    /// <summary>Preference of an id provider inside a key: lower is better.</summary>
    private static int Rank(string key) =>
        key.Contains("-tvdb-", StringComparison.Ordinal) ? 0
        : key.Contains("-tmdb-", StringComparison.Ordinal) ? 1
        : 2;

    private static string MoviePath(Title movie)
    {
        var (provider, id) = TitleKeys.MovieId(movie)!.Value;
        var folder = $"{Safe(WithoutTags(movie.Name))}{YearSuffix(movie.Year)} [{provider.ToLowerInvariant()}id-{id}]";
        return $"{MoviesFolder}/{folder}/{folder}.strm";
    }

    private static string EpisodePath(Title episode, Func<Title, (string Folder, string Name)> seriesFolder)
    {
        var (folder, seriesName) = seriesFolder(episode);
        var s = episode.Season!.Value;
        var e = episode.Episode!.Value;
        // A file holding several episodes keeps its range, so the viewer's Jellyfin lists every one of them.
        var end = episode.EpisodeEnd is { } last && last > e ? string.Create(CultureInfo.InvariantCulture, $"-E{last:00}") : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{ShowsFolder}/{folder}/Season {s:00}/{seriesName} S{s:00}E{e:00}{end}.strm");
    }

    /// <summary>
    /// One folder per series, whatever ids each Member knows it by: series sharing any id (even through
    /// a third Member) are one series, foldered under their most preferred id and the first Member's name.
    /// </summary>
    private static Func<Title, (string Folder, string Name)> SeriesFolders(IEnumerable<Title> episodes)
    {
        static List<string> Ids(Title ep) =>
            new[] { "Tvdb", "Tmdb", "Imdb" }
                .Where(p => ep.SeriesProviderIds is { } ids && TitleKeys.TryGet(ids, p, out _))
                .Select(p => { TitleKeys.TryGet(ep.SeriesProviderIds!, p, out var id); return $"{p.ToLowerInvariant()}:{id}"; })
                .ToList();

        var list = episodes.Select(ep => (Episode: ep, Ids: Ids(ep))).Where(x => x.Ids.Count > 0).ToList();
        var groups = new KeyGroups();
        foreach (var x in list)
        {
            groups.Join(x.Ids);
        }

        var folders = new Dictionary<string, (string Folder, string Name)>(StringComparer.Ordinal);
        foreach (var g in list.GroupBy(x => groups.Find(x.Ids[0]), StringComparer.Ordinal))
        {
            var name = Safe(WithoutTags(g.First().Episode.SeriesName ?? g.First().Episode.Name));
            var year = g.First().Episode.SeriesYear;
            var bestId = g.SelectMany(x => x.Ids).OrderBy(id => id.StartsWith("tvdb:", StringComparison.Ordinal) ? 0 : id.StartsWith("tmdb:", StringComparison.Ordinal) ? 1 : 2)
                .ThenBy(id => id, StringComparer.Ordinal).First();
            var (provider, id) = (bestId[..bestId.IndexOf(':')], bestId[(bestId.IndexOf(':') + 1)..]);
            folders[g.Key] = ($"{name}{YearSuffix(year)} [{provider}id-{id}]", name);
        }

        return ep => folders[groups.Find(Ids(ep)[0])];
    }

    /// <summary>Groups keys that were ever seen together, transitively (union-find).</summary>
    private sealed class KeyGroups
    {
        private readonly Dictionary<string, string> _parent = new(StringComparer.Ordinal);

        public void Join(IReadOnlyList<string> keys)
        {
            foreach (var k in keys)
            {
                _parent.TryAdd(k, k);
            }

            foreach (var k in keys.Skip(1))
            {
                _parent[Find(k)] = Find(keys[0]);
            }
        }

        public string Find(string key)
        {
            if (!_parent.TryGetValue(key, out var p))
            {
                return key;
            }

            while (p != key)
            {
                var grand = _parent[p];
                _parent[key] = grand;
                key = p;
                p = grand;
            }

            return key;
        }
    }

    private static string YearSuffix(int? year) => year is { } y ? string.Create(CultureInfo.InvariantCulture, $" ({y})") : string.Empty;

    /// <summary>
    /// Drops the trailing " (2015)" and " [tmdbid-358332]" tags a Jellyfin item keeps in its name until its metadata is
    /// fetched (the name is then the folder name). Without this the year and id appear twice, and the .strm is renamed,
    /// losing watch progress, once the owner's server fetches the real name.
    /// </summary>
    internal static string WithoutTags(string name) =>
        TrailingTag().Replace(name, string.Empty).Trim() is { Length: > 0 } bare ? bare : name;

    [System.Text.RegularExpressions.GeneratedRegex(@"(\s*(\(\d{4}\)|\[[^\[\]]*\]))+\s*$")]
    private static partial System.Text.RegularExpressions.Regex TrailingTag();

    /// <summary>Makes a name safe as a single path segment on Linux and Windows.</summary>
    internal static string Safe(string name)
    {
        var invalid = "<>:\"/\\|?*";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsControl(ch) || invalid.Contains(ch) ? ' ' : ch);
        }

        var cleaned = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        return cleaned.Length == 0 ? "Untitled" : cleaned;
    }
}
