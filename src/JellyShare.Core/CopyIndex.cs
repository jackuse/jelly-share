using System.Text.Json;

namespace JellyShare.Core;

/// <summary>
/// The Copies of every Remote title, written by the Sync and read at play time.
/// Sole owner of the file's location and format.
/// </summary>
public static class CopyIndex
{
    private const string FileName = "index.json";

    public static void Write(string dataFolder, IReadOnlyList<RemoteTitle> plan)
    {
        Directory.CreateDirectory(dataFolder);
        var path = Path.Combine(dataFolder, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(plan.ToDictionary(t => t.Key, t => t.Copies)));
        File.Move(tmp, path, overwrite: true);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Copy>> Load(string dataFolder)
    {
        var path = Path.Combine(dataFolder, FileName);
        if (!File.Exists(path))
        {
            return new Dictionary<string, IReadOnlyList<Copy>>();
        }

        var raw = JsonSerializer.Deserialize<Dictionary<string, List<Copy>>>(File.ReadAllText(path)) ?? [];
        return raw.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Copy>)kv.Value, StringComparer.Ordinal);
    }
}
