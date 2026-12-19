using System.Text.Json;
using System.Text.Json.Serialization;

namespace JellyShare.Core;

/// <summary>What the last Sync saw of one Member.</summary>
/// <param name="Reason">Why the Member is Offline or Revoked; null when Reachable.</param>
/// <param name="Titles">Titles in the Catalog in use: the fresh one, the cached one when Offline, none when Revoked.</param>
/// <param name="LastReachable">When a Sync last read this Member's Catalog; null if never.</param>
/// <param name="HeldDrop">Size of a Catalog that dropped sharply and was not applied yet (CircleSync); null if none.</param>
public sealed record MemberState(MemberStatus Status, string? Reason, int Titles, long? BitrateCap, DateTimeOffset? LastReachable, int? HeldDrop = null);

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
