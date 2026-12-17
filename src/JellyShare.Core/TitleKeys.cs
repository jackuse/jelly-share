using System.Globalization;

namespace JellyShare.Core;

/// <summary>
/// Stable identities for titles across Home servers, derived from TMDB/IMDB/TVDB ids.
/// A title with no usable id has no key and is never shared (see GLOSSARY: Sync).
/// </summary>
public static class TitleKeys
{
    /// <summary>All keys under which a title can be recognised, preferred key first.</summary>
    public static IReadOnlyList<string> All(Title title)
    {
        var keys = new List<string>();
        switch (title.Kind)
        {
            case TitleKind.Movie:
                AddIfPresent(keys, title.ProviderIds, "Tmdb", id => $"movie-tmdb-{id}");
                AddIfPresent(keys, title.ProviderIds, "Imdb", id => $"movie-imdb-{id}");
                break;
            case TitleKind.Episode when title.Season is { } s && title.Episode is { } e && title.SeriesProviderIds is { } ids:
                var suffix = string.Create(CultureInfo.InvariantCulture, $"s{s:00}e{e:00}");
                AddIfPresent(keys, ids, "Tvdb", id => $"episode-tvdb-{id}-{suffix}");
                AddIfPresent(keys, ids, "Tmdb", id => $"episode-tmdb-{id}-{suffix}");
                AddIfPresent(keys, ids, "Imdb", id => $"episode-imdb-{id}-{suffix}");
                break;
        }

        return keys;
    }

    /// <summary>The preferred key, or null when the title cannot be identified.</summary>
    public static string? Primary(Title title) => All(title).FirstOrDefault();

    /// <summary>The preferred key of the series an episode belongs to, or null.</summary>
    public static (string Provider, string Id)? SeriesId(Title episode)
    {
        if (episode.SeriesProviderIds is null)
        {
            return null;
        }

        foreach (var provider in new[] { "Tvdb", "Tmdb", "Imdb" })
        {
            if (TryGet(episode.SeriesProviderIds, provider, out var id))
            {
                return (provider, id);
            }
        }

        return null;
    }

    /// <summary>The preferred provider id of a movie, or null.</summary>
    public static (string Provider, string Id)? MovieId(Title movie)
    {
        foreach (var provider in new[] { "Tmdb", "Imdb" })
        {
            if (TryGet(movie.ProviderIds, provider, out var id))
            {
                return (provider, id);
            }
        }

        return null;
    }

    internal static bool TryGet(IReadOnlyDictionary<string, string> ids, string provider, out string value)
    {
        foreach (var (k, v) in ids)
        {
            if (string.Equals(k, provider, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
            {
                value = v.Trim();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static void AddIfPresent(List<string> keys, IReadOnlyDictionary<string, string> ids, string provider, Func<string, string> make)
    {
        if (TryGet(ids, provider, out var id))
        {
            keys.Add(make(id).ToLowerInvariant());
        }
    }
}
