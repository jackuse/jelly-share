using System.Text.Json;
using System.Text.Json.Serialization;

namespace JellyShare.Core;

/// <summary>What the last Sync saw of one Member.</summary>
/// <param name="Reason">Why the Member is Offline or Revoked; null when Reachable.</param>
/// <param name="Titles">Titles in the Catalog in use: the fresh one, the cached one when Offline, none when Revoked.</param>
/// <param name="LastReachable">When a Sync last read this Member's Catalog; null if never.</param>
/// <param name="HeldDrop">Size of a Catalog that dropped sharply and was not applied yet (CircleSync); null if none.</param>
/// <param name="Unidentified">Titles of that Catalog left out because they have no TMDB/IMDB/TVDB id.</param>
/// <param name="UnidentifiedNames">The first of them by name (at most <see cref="MaxUnidentifiedNames"/>), so their owner can find them.</param>
public sealed record MemberState(
    MemberStatus Status,
    string? Reason,
    int Titles,
    long? BitrateCap,
    DateTimeOffset? LastReachable,
    int? HeldDrop = null,
    int Unidentified = 0,
    IReadOnlyList<string>? UnidentifiedNames = null)
{
    public const int MaxUnidentifiedNames = 20;

    /// <summary>This state with the Unidentified fields filled from the Catalog in use.</summary>
    public MemberState WithUnidentified(IEnumerable<CatalogEntry> entries)
    {
        var names = entries
            .Where(e => TitleKeys.Primary(e.Title) is null)
            .Select(e => DisplayName(e.Title))
            .Order(StringComparer.Ordinal)
            .ToList();
        return this with { Unidentified = names.Count, UnidentifiedNames = names.Take(MaxUnidentifiedNames).ToList() };
    }

    /// <summary>The title as its owner would recognise it, without the year and id tags a folder name carries.</summary>
    private static string DisplayName(Title t)
    {
        if (t.Kind == TitleKind.Episode && t.Season is { } s && t.Episode is { } e)
        {
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{CirclePlanner.WithoutTags(t.SeriesName ?? t.Name)} S{s:00}E{e:00}");
        }

        var name = CirclePlanner.WithoutTags(t.Name);
        return t.Year is { } y ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} ({y})") : name;
    }
}

/// <summary>What the last Sync saw of the Circle. Written by every Sync, read by the config page.</summary>
public sealed record CircleState(DateTimeOffset? LastSync, int RemoteTitles, IReadOnlyDictionary<string, MemberState> Members)
{
    private const string FileName = "status.json";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static CircleState Empty { get; } = new(null, 0, new Dictionary<string, MemberState>());

    public static CircleState Load(string dataFolder)
    {
        var path = Path.Combine(dataFolder, FileName);
        if (!File.Exists(path))
        {
            return Empty;
        }

        try
        {
            return JsonSerializer.Deserialize<CircleState>(File.ReadAllText(path), Json) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public void Save(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        var path = Path.Combine(dataFolder, FileName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
