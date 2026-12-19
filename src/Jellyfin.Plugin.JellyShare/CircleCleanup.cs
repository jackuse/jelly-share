using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// Removes from the library the Circle items whose .strm (or folder) the Sync deleted. Jellyfin's own scan does
/// not when a Circle library ends up empty: it then treats the folder as an unmounted disk and keeps every item,
/// so a revoked or removed Member's titles would stay listed, and fail to play.
/// </summary>
internal static class CircleCleanup
{
    public static int RemoveGone(ILibraryManager library, string circleRoot, ILogger log)
    {
        if (!Directory.Exists(circleRoot))
        {
            return 0; // never wipe everything because the folder itself is missing
        }

        var prefix = circleRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var gone = library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.Season, BaseItemKind.Series],
                Recursive = true,
            })
            .Where(i => i.Path is { } p && p.StartsWith(prefix, StringComparison.Ordinal) && !File.Exists(p) && !Directory.Exists(p))
            .OrderByDescending(i => i.Path!.Length) // episodes before their season, seasons before their series
            .ToList();

        var removed = 0;
        foreach (var item in gone)
        {
            if (library.GetItemById(item.Id) is null)
            {
                continue; // already deleted with its parent
            }

            library.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false });
            removed++;
        }

        if (removed > 0)
        {
            log.LogInformation("Jelly Share: removed {Count} Circle items whose .strm is gone", removed);
        }

        return removed;
    }
}
