namespace JellyShare.Core;

/// <summary>Counts of what one Sync changed on disk.</summary>
public sealed record StrmChanges(int Added, int Updated, int Removed)
{
    public bool Any => Added + Updated + Removed > 0;
}

/// <summary>
/// Makes a Circle library folder hold exactly the wanted .strm files (and the subtitle files listed to keep).
/// It only ever deletes files the plugin owns (.strm and text subtitles) and the folders they leave empty
/// (never the root itself, which a library points at), so nothing else in the folder is lost.
/// </summary>
public static class StrmFolder
{
    /// <summary>Extensions of the files the plugin writes into Circle libraries.</summary>
    public static readonly IReadOnlySet<string> OwnedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".strm", ".srt", ".ass", ".ssa", ".vtt" };

    /// <summary>
    /// Whether a path is the Circle folder or under it: the one rule for "is this a Remote title". A neighbour folder
    /// whose name only starts the same (circle-old) is not inside.
    /// </summary>
    public static bool IsInside(string circleRoot, string? path)
    {
        if (path is null)
        {
            return false;
        }

        var root = circleRoot.TrimEnd(Path.DirectorySeparatorChar);
        return path.TrimEnd(Path.DirectorySeparatorChar) == root
               || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static StrmChanges Apply(string root, IReadOnlyDictionary<string, string> wanted, IEnumerable<string>? alsoKeep = null)
    {
        Directory.CreateDirectory(root);
        var rootFull = Path.GetFullPath(root);
        int added = 0, updated = 0, removed = 0;
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relative in alsoKeep ?? [])
        {
            keep.Add(Path.GetFullPath(Path.Combine(rootFull, relative)));
        }

        foreach (var (relative, content) in wanted)
        {
            var full = Path.GetFullPath(Path.Combine(rootFull, relative));
            if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Path escapes the Circle library folder: {relative}", nameof(wanted));
            }

            keep.Add(full);
            if (File.Exists(full))
            {
                if (File.ReadAllText(full) == content)
                {
                    continue;
                }

                updated++;
            }
            else
            {
                added++;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        foreach (var file in Directory.EnumerateFiles(rootFull, "*", SearchOption.AllDirectories))
        {
            if (OwnedExtensions.Contains(Path.GetExtension(file)) && !keep.Contains(file))
            {
                File.Delete(file);
                removed++;
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(rootFull, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }

        return new StrmChanges(added, updated, removed);
    }
}
