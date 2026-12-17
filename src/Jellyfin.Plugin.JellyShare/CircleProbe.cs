using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyShare;

/// <summary>
/// Jellyfin never probes a .strm on its own: until it does, a Remote title has no runtime, no subtitle tracks,
/// and a stream format that may be stale. This asks for that probe.
/// </summary>
internal static class CircleProbe
{
    public static void Queue(IProviderManager providers, IFileSystem fileSystem, BaseItem item, RefreshPriority priority) =>
        providers.QueueRefresh(
            item.Id,
            new MetadataRefreshOptions(new DirectoryService(fileSystem))
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.None,
                EnableRemoteContentProbe = true,
            },
            priority);
}

/// <summary>
/// After each library scan, probes the Remote titles never probed yet (no runtime), so a freshly synced title
/// shows its runtime and subtitle tracks before anyone plays it.
/// </summary>
public sealed class CircleProbeTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<CircleProbeTask> _log;

    public CircleProbeTask(ILibraryManager library, IProviderManager providers, IFileSystem fileSystem, ILogger<CircleProbeTask> log)
    {
        _library = library;
        _providers = providers;
        _fileSystem = fileSystem;
        _log = log;
    }

    public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance is not { } plugin)
        {
            return Task.CompletedTask;
        }

        var unprobed = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
                Recursive = true,
                IsVirtualItem = false,
            })
            .Where(i => i.Path is { } p && p.StartsWith(plugin.CircleRoot, StringComparison.Ordinal) && i.RunTimeTicks is null or 0)
            .ToList();

        foreach (var item in unprobed)
        {
            CircleProbe.Queue(_providers, _fileSystem, item, RefreshPriority.Low);
        }

        if (unprobed.Count > 0)
        {
            _log.LogInformation("Jelly Share: probing {Count} Remote titles never probed yet", unprobed.Count);
        }

        progress.Report(100);
        return Task.CompletedTask;
    }
}
