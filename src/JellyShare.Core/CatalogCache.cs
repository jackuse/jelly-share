using System.Text.Json;

namespace JellyShare.Core;

/// <summary>
/// Last Catalog successfully read from each Member. When a Member's Home server is offline,
/// its titles stay listed from this cache instead of disappearing (docs/design.md).
/// </summary>
public sealed class CatalogCache
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _dir;

    public CatalogCache(string dir)
    {
        _dir = dir;
    }

    public void Save(MemberCatalog catalog)
    {
        Directory.CreateDirectory(_dir);
        var tmp = PathFor(catalog.Member) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(catalog, Json));
        File.Move(tmp, PathFor(catalog.Member), overwrite: true);
    }

    public MemberCatalog? Load(string member)
    {
        var path = PathFor(member);
        return File.Exists(path) ? JsonSerializer.Deserialize<MemberCatalog>(File.ReadAllText(path), Json) : null;
    }

    /// <summary>Forgets one Member's last Catalog (they Revoked our Circle account).</summary>
    public void Remove(string member)
    {
        if (File.Exists(PathFor(member)))
        {
            File.Delete(PathFor(member));
        }
    }

    /// <summary>Forgets every Member not in the list (they left the Circle).</summary>
    public void Prune(IEnumerable<string> members)
    {
        if (!Directory.Exists(_dir))
        {
            return;
        }

        var keep = members.Select(PathFor).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            if (!keep.Contains(file))
            {
                File.Delete(file);
            }
        }
    }

    private string PathFor(string member) => Path.Combine(_dir, CirclePlanner.Safe(member).Replace(' ', '_') + ".json");
}
