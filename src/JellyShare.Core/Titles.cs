namespace JellyShare.Core;

/// <summary>What kind of title a catalog entry is.</summary>
public enum TitleKind
{
    Movie,
    Episode,
}

/// <summary>
/// A title as described by a Home server, independent of where its file lives.
/// EpisodeEnd is the last episode of a file holding several (S01E01-E02); null for one episode.
/// </summary>
public sealed record Title(
    TitleKind Kind,
    string Name,
    int? Year,
    IReadOnlyDictionary<string, string> ProviderIds,
    string? SeriesName = null,
    int? SeriesYear = null,
    IReadOnlyDictionary<string, string>? SeriesProviderIds = null,
    int? Season = null,
    int? Episode = null,
    int? EpisodeEnd = null);

/// <summary>A subtitle file sitting next to a Copy on its owner's Home server.</summary>
public sealed record ExternalSubtitle(int Index, string Codec, string? Language, bool IsForced, bool IsHearingImpaired);

/// <summary>
/// One entry of a Member's Catalog: a title, the item id on that Member's Home server, and its external subtitles.
/// Media sums up the file (its streams and runtime): when it changes, the Home server must probe the title again.
/// </summary>
public sealed record CatalogEntry(Title Title, string ItemId, IReadOnlyList<ExternalSubtitle>? Subtitles = null, string? Media = null);

/// <summary>Everything one Member's Home server makes visible to the Circle, and the Circle bitrate cap it was read under.</summary>
public sealed record MemberCatalog(string Member, IReadOnlyList<CatalogEntry> Entries, long? BitrateCap = null);

/// <summary>One file of a title on one Member's Home server.</summary>
public sealed record Copy(string Member, string ItemId);

/// <summary>A Remote title to materialise in the Circle libraries.</summary>
public sealed record RemoteTitle(string Key, TitleKind Kind, string RelativePath, IReadOnlyList<Copy> Copies);
